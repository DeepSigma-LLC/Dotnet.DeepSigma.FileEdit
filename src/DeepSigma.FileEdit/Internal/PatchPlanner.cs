namespace DeepSigma.FileEdit.Internal;

/// <summary>Plans one file's part of a patch: create, delete, or modify by hunks.</summary>
internal static class PatchPlanner
{

    /// <summary>A new file's text is the hunks' added lines, ending with a newline unless the patch says otherwise.</summary>
    public static Outcome<EditPlan> PlanCreate(RootedPath target, FilePatch patch)
    {
        if (patch.Hunks.SelectMany(h => h.Lines).Any(l => l.Kind != '+'))
            return Invalid(target, $"the patch creates '{target.RelativePath}' but has context or removed lines for it.");

        string[] lines = [.. patch.Hunks.SelectMany(h => h.Lines).Select(l => l.Text)];
        bool noNewline = patch.Hunks.Count > 0 && patch.Hunks[^1].NewNoNewline;
        string text = lines.Length == 0 ? "" : string.Join('\n', lines) + (noNewline ? "" : "\n");
        return new EditPlan([new TextSpan(0, 0, text)], $"Created '{target.RelativePath}'.");
    }

    /// <summary>A file is deleted only if the patch's removed lines are exactly the whole file.</summary>
    public static Outcome<EditPlan> PlanDelete(RootedPath target, TextDocument document, FilePatch patch)
    {
        if (patch.Hunks.SelectMany(h => h.Lines).Any(l => l.Kind != '-'))
            return Invalid(target, $"the patch deletes '{target.RelativePath}' but has context or added lines for it.");

        string[] expected = [.. patch.Hunks.SelectMany(h => h.Lines).Select(l => l.Text)];
        string[] actual = document.Lines.Contents();
        if (!expected.SequenceEqual(actual))
            return EditResult.Fail(EditStatus.NoMatch,
                $"'{target.RelativePath}' was not deleted: its content differs from the lines the patch removes " +
                $"({Messages.Plural(actual.Length, "line")} in the file, {Messages.Plural(expected.Length, "line")} in the patch).", target);
        return new EditPlan([new TextSpan(0, document.Text.Length, "")], $"Deleted '{target.RelativePath}'.");
    }

    /// <summary>
    /// Locates each hunk, in order, after the previous one. A hunk applies at its stated line if its context and
    /// removed lines match there exactly (line endings aside). Otherwise it may apply elsewhere, but only if those
    /// lines match at exactly one place; more than one is <see cref="EditStatus.Ambiguous"/>, none is
    /// <see cref="EditStatus.NoMatch"/>. Each run of removed and added lines between context lines becomes one line
    /// change, so context lines, and their line endings, are never rewritten.
    /// </summary>
    public static Outcome<EditPlan> PlanModify(RootedPath target, TextDocument document, FilePatch patch)
    {
        string[] fileLines = document.Lines.Contents();
        List<LineChange> changes = [];
        List<string> offsets = [];
        bool? finalNewline = null;
        int searchFrom = 0; // 0-based: hunks must come after the previous hunk

        for (int h = 0; h < patch.Hunks.Count; h++)
        {
            var hunk = patch.Hunks[h];
            string[] old = hunk.OldLines;
            string where = $"hunk {h + 1} ({hunk.Header}) of '{target.RelativePath}'";
            int stated = hunk.OldCount == 0 ? hunk.OldStart : hunk.OldStart - 1; // 0-based index of the first old line

            int position;
            if (old.Length == 0)
            {
                // Nothing to match: a pure insertion must go exactly where it says.
                if (stated < searchFrom || stated > fileLines.Length)
                    return EditResult.Fail(EditStatus.NoMatch, $"{where} inserts after line {hunk.OldStart}, which is not a valid position in the file.", target);
                position = stated;
            }
            else if (stated >= searchFrom && MatchesAt(fileLines, old, stated))
            {
                position = stated;
            }
            else
            {
                List<int> found = [];
                for (int at = searchFrom; at + old.Length <= fileLines.Length; at++)
                    if (MatchesAt(fileLines, old, at))
                        found.Add(at);

                if (found.Count == 0)
                    return EditResult.Fail(EditStatus.NoMatch,
                        $"{where} does not apply: its context and removed lines were not found. It expects, at line {hunk.OldStart}:\n{Messages.Quote(old)}", target);
                if (found.Count > 1)
                    return EditResult.Fail(EditStatus.Ambiguous,
                        $"{where} does not match at line {hunk.OldStart}, and its lines match at {found.Count} other places " +
                        $"(lines {Messages.NumberList([.. found.Select(i => i + 1)])}), so it cannot be placed safely. Add context to make it unique.", target);
                position = found[0];
                offsets.Add($"hunk {h + 1} at offset {(position - stated > 0 ? "+" : "")}{position - stated}");
            }

            // One change per run of '-'/'+' lines; `line` tracks the 0-based old line under the cursor.
            int line = position;
            for (int i = 0; i < hunk.Lines.Count;)
            {
                if (hunk.Lines[i].Kind == ' ')
                {
                    line++;
                    i++;
                    continue;
                }
                int runStart = line;
                List<string> added = [];
                for (; i < hunk.Lines.Count && hunk.Lines[i].Kind != ' '; i++)
                {
                    if (hunk.Lines[i].Kind == '-') line++;
                    else added.Add(hunk.Lines[i].Text);
                }
                changes.Add(new LineChange(runStart + 1, line, [.. added], Order: changes.Count));
            }

            // A hunk that reaches the end of the file decides the final newline if it carries markers.
            if (position + old.Length == fileLines.Length && (hunk.NewNoNewline || hunk.OldNoNewline))
                finalNewline = !hunk.NewNoNewline;
            searchFrom = position + old.Length;
        }

        string message = $"Patched '{target.RelativePath}' ({Messages.Plural(patch.Hunks.Count, "hunk")}" +
                         (offsets.Count > 0 ? $"; {string.Join(", ", offsets)}" : "") + ").";
        return new EditPlan(LineSpanBuilder.ToSpans(document, changes, finalNewline), message);
    }

    /// <summary>Whether the file's lines starting at 0-based <paramref name="at"/> are exactly <paramref name="old"/>.</summary>
    private static bool MatchesAt(string[] fileLines, string[] old, int at) =>
        at >= 0 && at + old.Length <= fileLines.Length && fileLines.AsSpan(at, old.Length).SequenceEqual(old);

    private static EditResult Invalid(RootedPath target, string message) =>
        EditResult.Invalid($"Invalid patch: {message}", target);
}
