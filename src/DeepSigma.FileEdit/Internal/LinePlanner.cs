namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// Plans a batch of <see cref="LineEdit"/>s: validates each edit against the file (naming bad ones as edits[i]),
/// rejects overlaps, checks expected text, then hands the changes to <see cref="LineSpanBuilder"/>. A file without a
/// final newline still has none afterwards.
/// </summary>
internal static class LinePlanner
{
    public static Outcome<EditPlan> Plan(RootedPath target, TextDocument document, IReadOnlyList<LineEdit?> edits)
    {
        if (edits.Count == 0)
            return Invalid(target, "The batch has no edits.");

        var lines = document.Lines;
        List<LineChange> changes = [with(capacity: edits.Count)];
        for (int i = 0; i < edits.Count; i++)
        {
            if (Validate(i, edits[i], lines.Count, target) is { } invalid)
                return invalid;
            var edit = edits[i]!;
            int end = edit.Kind == LineEditKind.Insert ? edit.StartLine - 1 : edit.EndLine ?? edit.StartLine;
            changes.Add(new LineChange(edit.StartLine, end, edit.Text?.SplitIntoLines() ?? [], Order: i));
        }

        if (FindOverlap(changes) is { } overlap)
            return Invalid(target, overlap);

        foreach (var change in changes.Where(c => !c.IsInsert))
        {
            if (edits[change.Order]!.ExpectedText is not { } expected)
                continue;
            string[] actual = [.. Enumerable.Range(change.Start, change.End - change.Start + 1).Select(lines.Content)];
            if (!actual.AsSpan().SequenceEqual(expected.SplitIntoLines()))
                return EditResult.Fail(EditStatus.NoMatch,
                    $"edits[{change.Order}]: the text of {Range(change)} does not match expectedText; nothing was changed. It currently reads:\n{Messages.Quote(actual)}", target);
        }

        // An insert's range is empty (End = Start - 1), so End - Start + 1 counts removed lines for every kind.
        int added = changes.Sum(c => c.Lines.Length), removed = changes.Sum(c => c.End - c.Start + 1);
        string message = $"Applied {Messages.Plural(changes.Count, "line edit")} to '{target.RelativePath}' " +
                         $"(+{added} -{removed} lines; {lines.Count} -> {lines.Count + added - removed}).";
        return new EditPlan(LineSpanBuilder.ToSpans(document, changes), message);
    }

    private static EditResult? Validate(int index, LineEdit? edit, int lineCount, RootedPath target)
    {
        string where = $"edits[{index}]";
        if (edit is null)
            return Invalid(target, $"{where} is null.");
        if (!Enum.IsDefined(edit.Kind))
            return Invalid(target, $"{where} has an unknown kind ({(int)edit.Kind}).");

        if (edit.Kind == LineEditKind.Insert)
        {
            if (edit.Text is null)
                return Invalid(target, $"{where}: Insert needs text.");
            if (edit.EndLine is { } end && end != edit.StartLine)
                return Invalid(target, $"{where}: Insert takes only startLine (the line to insert before), not endLine.");
            if (edit.ExpectedText is not null)
                return Invalid(target, $"{where}: expectedText does not apply to Insert.");
            if (edit.StartLine < 1 || edit.StartLine > lineCount + 1)
                return Invalid(target, $"{where}: cannot insert before line {edit.StartLine}; the file has {Messages.Plural(lineCount, "line")}, " +
                                       $"so startLine must be 1 to {lineCount + 1} ({lineCount + 1} appends).");
            return null;
        }

        if (edit.Kind == LineEditKind.Replace && edit.Text is null)
            return Invalid(target, $"{where}: Replace needs text; to remove lines, use Delete.");
        if (edit.Kind == LineEditKind.Delete && edit.Text is not null)
            return Invalid(target, $"{where}: Delete takes no text.");

        int start = edit.StartLine, last = edit.EndLine ?? edit.StartLine;
        if (start < 1 || last < start || last > lineCount)
            return Invalid(target, $"{where}: lines {start}-{last} are not a valid range in a file with {Messages.Plural(lineCount, "line")}.");
        return null;
    }

    /// <summary>Two ranges overlap if they share a line; an insert overlaps a range if it falls strictly inside it.</summary>
    private static string? FindOverlap(List<LineChange> changes)
    {
        var ranges = changes.Where(c => !c.IsInsert).OrderBy(c => c.Start).ToList();
        for (int i = 1; i < ranges.Count; i++)
            if (ranges[i].Start <= ranges[i - 1].End)
                return $"edits[{ranges[i - 1].Order}] ({Range(ranges[i - 1])}) and edits[{ranges[i].Order}] ({Range(ranges[i])}) overlap.";

        foreach (var insert in changes.Where(c => c.IsInsert))
            foreach (var range in ranges)
                if (insert.Start > range.Start && insert.Start <= range.End)
                    return $"edits[{insert.Order}] inserts before line {insert.Start}, inside edits[{range.Order}] ({Range(range)}).";
        return null;
    }

    private static string Range(LineChange change) => change.Start == change.End ? $"line {change.Start}" : $"lines {change.Start}-{change.End}";


    private static EditResult Invalid(RootedPath target, string message) => EditResult.Invalid(message, target);
}
