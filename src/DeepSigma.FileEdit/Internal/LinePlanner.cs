using System.Text;

namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// Plans a batch of line edits. After validation, edits that touch the same or adjacent lines are grouped into
/// blocks, and each block becomes one span that rewrites exactly those lines. Grouping adjacent edits keeps the end of
/// the file simple: deleting or replacing through the last line can then drop or keep the final line ending in one place.
/// <para>
/// Line endings: new lines get the file's most common line ending, except that the last line a block writes keeps the
/// ending of the last original line it replaces. Untouched lines are never changed. A file without a final newline
/// still has none afterwards.
/// </para>
/// </summary>
internal static class LinePlanner
{
    private const int MaxQuotedChars = 1000;

    public static PlanOutcome Plan(RootedPath target, TextDocument document, IReadOnlyList<LineEdit?> edits)
    {
        if (edits.Count == 0)
            return Invalid(target, "The batch has no edits.");

        int lineCount = document.LineCount;
        var items = new List<Item>(edits.Count);
        for (int i = 0; i < edits.Count; i++)
        {
            if (Validate(i, edits[i], lineCount, target) is { } invalid)
                return invalid;
            var edit = edits[i]!;
            items.Add(new Item(i, edit.Kind, edit.StartLine, edit.Kind == LineEditKind.Insert ? edit.StartLine - 1 : edit.EndLine ?? edit.StartLine,
                edit.Text is null ? [] : SplitLines(edit.Text)));
        }

        if (FindOverlap(items) is { } overlap)
            return Invalid(target, overlap);

        foreach (var item in items)
        {
            if (edits[item.Index]!.ExpectedText is { } expected && item.Kind != LineEditKind.Insert)
            {
                string actual = string.Join('\n', Enumerable.Range(item.Start, item.End - item.Start + 1).Select(document.LineContent));
                if (actual != string.Join('\n', SplitLines(expected)))
                    return FileStore.Fail(EditStatus.NoMatch,
                        $"edits[{item.Index}]: the text of {Range(item)} does not match expectedText; nothing was changed. It currently reads:\n{Quote(actual)}", target);
            }
        }

        var spans = ToSpans(document, items);

        int added = items.Sum(i => i.Lines.Length), removed = items.Where(i => i.Kind != LineEditKind.Insert).Sum(i => i.End - i.Start + 1);
        string message = $"Applied {Count(items.Count, "line edit")} to '{target.RelativePath}' " +
                         $"(+{added} -{removed} lines; {lineCount} -> {lineCount + added - removed}).";
        return new EditPlan(spans, message);
    }

    /// <summary>
    /// A validated, non-overlapping line change. For Insert, the range is empty: Start is the line inserted before and
    /// End = Start - 1. <paramref name="Index"/> orders inserts at the same line.
    /// </summary>
    internal sealed record Item(int Index, LineEditKind Kind, int Start, int End, string[] Lines);

    /// <summary>
    /// Turns validated, non-overlapping line changes into spans: one per block of touching lines. Shared by line edits
    /// and patches.
    /// </summary>
    /// <param name="document">The file.</param>
    /// <param name="items">The changes.</param>
    /// <param name="finalNewline">
    /// Whether the file must end with a line ending when a change reaches the end of the file. Null keeps the file's
    /// current state; patches set it from "\ No newline at end of file" markers.
    /// </param>
    internal static TextSpan[] ToSpans(TextDocument document, List<Item> items, bool? finalNewline = null)
    {
        string newline = document.DominantNewline ?? "\n";
        return [.. Blocks(items).Select(block => ToSpan(document, block, newline, finalNewline))];
    }

    private static EditResult? Validate(int index, LineEdit? edit, int lineCount, RootedPath target)
    {
        string where = $"edits[{index}]";
        if (edit is null)
            return Invalid(target, $"{where} is null.");
        if (!Enum.IsDefined(edit.Kind))
            return Invalid(target, $"{where} has an unknown kind ({(int)edit.Kind}).");
        if (edit.Text?.Contains('\0') == true)
            return Invalid(target, $"{where}: the text contains NUL characters; this library only writes text files.");

        if (edit.Kind == LineEditKind.Insert)
        {
            if (edit.Text is null)
                return Invalid(target, $"{where}: Insert needs text.");
            if (edit.EndLine is { } end && end != edit.StartLine)
                return Invalid(target, $"{where}: Insert takes only startLine (the line to insert before), not endLine.");
            if (edit.ExpectedText is not null)
                return Invalid(target, $"{where}: expectedText does not apply to Insert.");
            if (edit.StartLine < 1 || edit.StartLine > lineCount + 1)
                return Invalid(target, $"{where}: cannot insert before line {edit.StartLine}; the file has {Count(lineCount, "line")}, " +
                                       $"so startLine must be 1 to {lineCount + 1} ({lineCount + 1} appends).");
            return null;
        }

        if (edit.Kind == LineEditKind.Replace && edit.Text is null)
            return Invalid(target, $"{where}: Replace needs text; to remove lines, use Delete.");
        if (edit.Kind == LineEditKind.Delete && edit.Text is not null)
            return Invalid(target, $"{where}: Delete takes no text.");

        int start = edit.StartLine, last = edit.EndLine ?? edit.StartLine;
        if (start < 1 || last < start || last > lineCount)
            return Invalid(target, $"{where}: lines {start}-{last} are not a valid range in a file with {Count(lineCount, "line")}.");
        return null;
    }

    /// <summary>Two ranges overlap if they share a line; an insert overlaps a range if it falls strictly inside it.</summary>
    private static string? FindOverlap(List<Item> items)
    {
        var ranges = items.Where(i => i.Kind != LineEditKind.Insert).OrderBy(i => i.Start).ToList();
        for (int i = 1; i < ranges.Count; i++)
            if (ranges[i].Start <= ranges[i - 1].End)
                return $"edits[{ranges[i - 1].Index}] ({Range(ranges[i - 1])}) and edits[{ranges[i].Index}] ({Range(ranges[i])}) overlap.";

        foreach (var insert in items.Where(i => i.Kind == LineEditKind.Insert))
            foreach (var range in ranges)
                if (insert.Start > range.Start && insert.Start <= range.End)
                    return $"edits[{insert.Index}] inserts before line {insert.Start}, inside edits[{range.Index}] ({Range(range)}).";
        return null;
    }

    /// <summary>
    /// Groups items into blocks of touching lines, in file order. An insert before line N touches a range that starts
    /// at N or ends at N - 1; ranges touch when they are adjacent. Within a block, items are in the order they apply:
    /// by line, inserts before a range at the same line, and otherwise in batch order.
    /// </summary>
    private static List<List<Item>> Blocks(List<Item> items)
    {
        var ordered = items.OrderBy(i => i.Start).ThenBy(i => i.Kind == LineEditKind.Insert ? 0 : 1).ThenBy(i => i.Index);
        List<List<Item>> blocks = [];
        int blockEnd = int.MinValue; // the last original line the current block covers
        foreach (var item in ordered)
        {
            if (blocks.Count > 0 && item.Start <= blockEnd + 1)
            {
                blocks[^1].Add(item);
                blockEnd = Math.Max(blockEnd, item.End);
            }
            else
            {
                blocks.Add([item]);
                blockEnd = item.End;
            }
        }
        return blocks;
    }

    private static TextSpan ToSpan(TextDocument document, List<Item> block, string newline, bool? finalNewline)
    {
        int first = block[0].Start;
        int last = block.Max(i => i.End); // < first when the block only inserts
        string[] lines = [.. block.SelectMany(i => i.Lines)];
        int lineCount = document.LineCount;
        int length = document.Text.Length;

        if (last < first)
        {
            // Only inserts, before line `first`.
            if (first <= lineCount)
                return new TextSpan(document.LineStart(first), 0, Terminated(lines, newline, newline));

            // Appending. After a last line without a line ending, start with one so the new lines are separate.
            bool lastLineEnded = lineCount == 0 || document.EndsWithNewline;
            string appended = string.Join(newline, lines) + (finalNewline ?? lastLineEnded ? newline : "");
            return new TextSpan(length, 0, lastLineEnded ? appended : newline + appended);
        }

        int start = document.LineStart(first);
        string lastEnding = document.LineEnding(last);
        if (last < lineCount)
            return new TextSpan(start, document.LineEnd(last) - start, Terminated(lines, newline, lastEnding));

        // The block runs through the last line, so it decides whether the file ends with a line ending.
        bool endWithNewline = finalNewline ?? lastEnding.Length > 0;
        if (lines.Length > 0)
            return new TextSpan(start, length - start,
                string.Join(newline, lines) + (endWithNewline ? (lastEnding.Length > 0 ? lastEnding : newline) : ""));
        if (first == 1 || endWithNewline)
            return new TextSpan(start, length - start, ""); // what remains ends with the previous line's own ending
        int previousContentEnd = document.LineContentEnd(first - 1); // also remove the line ending before the block
        return new TextSpan(previousContentEnd, length - previousContentEnd, "");
    }

    /// <summary>Each line followed by <paramref name="newline"/>, except the last, which gets <paramref name="lastEnding"/>.</summary>
    private static string Terminated(string[] lines, string newline, string lastEnding)
    {
        var builder = new StringBuilder();
        for (int i = 0; i < lines.Length; i++)
            builder.Append(lines[i]).Append(i == lines.Length - 1 ? lastEnding : newline);
        return builder.ToString();
    }

    /// <summary>Splits text into lines: one trailing line ending is dropped first, so "a\n" and "a" are both ["a"], and "" is [""].</summary>
    internal static string[] SplitLines(string text)
    {
        if (text.EndsWith("\r\n", StringComparison.Ordinal)) text = text[..^2];
        else if (text.EndsWith('\n') || text.EndsWith('\r')) text = text[..^1];
        return TextDocument.NormalizeNewlines(text, "\n").Split('\n');
    }

    private static string Range(Item item) => item.Start == item.End ? $"line {item.Start}" : $"lines {item.Start}-{item.End}";

    private static string Quote(string text) => text.Length <= MaxQuotedChars ? text : text[..MaxQuotedChars] + "\n…";

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    private static EditResult Invalid(RootedPath target, string message) => FileStore.Fail(EditStatus.InvalidEdit, message, target);
}
