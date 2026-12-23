using System.Text;

namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// Builds a unified diff (3 lines of context) from the spans an edit applied, rather than by diffing whole files:
/// each span is widened to the full lines it touches, nearby regions are merged, and lines that come out the same
/// at the start and end of a region are trimmed. The cost is proportional to the changed regions; the old text's line
/// index is reused from the document. Lines are written without their line endings; a line that has none (the last
/// line of a file with no final newline) is followed by "\ No newline at end of file". The output is accepted by
/// ApplyPatch.
/// </summary>
internal static class UnifiedDiff
{
    private const int Context = 3;

    /// <param name="path">The file's path relative to the root, used in the "---"/"+++" headers.</param>
    /// <param name="old">The text before the edit, with its line index ("" for a file being created).</param>
    /// <param name="sorted">The spans, sorted and non-overlapping, as returned by <see cref="Spans.TryApply"/>.</param>
    /// <param name="oldExists">False when the file is being created ("--- /dev/null").</param>
    /// <param name="newExists">False when the file is being deleted ("+++ /dev/null").</param>
    /// <returns>The diff, or "" when the edit changes an existing file's text not at all.</returns>
    public static string Build(string path, LineIndex old, IReadOnlyList<TextSpan> sorted, bool oldExists = true, bool newExists = true)
    {
        var changes = FindChanges(old, sorted);
        if (changes.Count == 0 && oldExists && newExists)
            return ""; // creating or deleting an empty file still gets its headers

        var diff = new StringBuilder();
        diff.Append(oldExists ? $"--- a/{path}\n" : "--- /dev/null\n");
        diff.Append(newExists ? $"+++ b/{path}\n" : "+++ /dev/null\n");

        // Line positions below are 0-based (line n is old.Line(n + 1)); headers convert to 1-based.
        int delta = 0; // new line number minus old line number, before the current hunk
        for (int first = 0; first < changes.Count;)
        {
            // Group changes whose context would touch or overlap into one hunk.
            int last = first;
            while (last + 1 < changes.Count && changes[last + 1].OldStart - changes[last].OldEnd <= 2 * Context)
                last++;

            int hunkStart = Math.Max(0, changes[first].OldStart - Context);
            int hunkEnd = Math.Min(old.Count, changes[last].OldEnd + Context);
            int oldCount = hunkEnd - hunkStart;
            int hunkDelta = 0;
            for (int i = first; i <= last; i++)
                hunkDelta += changes[i].NewLines.Length - changes[i].OldLines.Length;
            int newCount = oldCount + hunkDelta;

            diff.Append($"@@ -{HeaderStart(hunkStart, oldCount)},{oldCount} +{HeaderStart(hunkStart + delta, newCount)},{newCount} @@\n");

            int line = hunkStart;
            for (int i = first; i <= last; i++)
            {
                var change = changes[i];
                for (; line < change.OldStart; line++)
                    AppendLine(diff, ' ', old.Line(line + 1));
                foreach (var removed in change.OldLines)
                    AppendLine(diff, '-', removed);
                foreach (var added in change.NewLines)
                    AppendLine(diff, '+', added);
                line = change.OldEnd;
            }
            for (; line < hunkEnd; line++)
                AppendLine(diff, ' ', old.Line(line + 1));

            delta += hunkDelta;
            first = last + 1;
        }
        return diff.ToString();
    }

    /// <summary>A replaced block of whole lines. Line positions are 0-based, in the old text.</summary>
    private sealed record Change(int OldStart, string[] OldLines, string[] NewLines)
    {
        public int OldEnd => OldStart + OldLines.Length;
    }

    private static List<Change> FindChanges(LineIndex old, IReadOnlyList<TextSpan> sorted)
    {
        List<Change> changes = [];
        string oldText = old.Text;
        int lineCount = old.Count;

        for (int i = 0; i < sorted.Count;)
        {
            // The whole lines [regionStart, regionEnd) that this span touches, extended by any following
            // spans that touch the same or adjacent lines.
            int regionStart = FirstLine(sorted[i].Start);
            int regionEnd = EndLine(sorted[i].End);
            int j = i;
            while (j + 1 < sorted.Count && FirstLine(sorted[j + 1].Start) <= regionEnd)
                regionEnd = Math.Max(regionEnd, EndLine(sorted[++j].End));

            int startOffset = OffsetOf(regionStart);
            int endOffset = OffsetOf(regionEnd);
            var newRegion = new StringBuilder();
            int position = startOffset;
            for (int k = i; k <= j; k++)
            {
                newRegion.Append(oldText, position, sorted[k].Start - position).Append(sorted[k].NewText);
                position = sorted[k].End;
            }
            newRegion.Append(oldText, position, endOffset - position);

            string[] oldLines = oldText[startOffset..endOffset].SplitLinesWithEndings();
            string[] newLines = newRegion.ToString().SplitLinesWithEndings();
            int prefix = oldLines.AsSpan().CommonPrefixLength(newLines);
            int suffix = 0;
            while (suffix < oldLines.Length - prefix && suffix < newLines.Length - prefix
                   && oldLines[^(suffix + 1)] == newLines[^(suffix + 1)])
                suffix++;

            if (oldLines.Length - prefix - suffix > 0 || newLines.Length - prefix - suffix > 0)
                changes.Add(new Change(regionStart + prefix, oldLines[prefix..^suffix], newLines[prefix..^suffix]));
            i = j + 1;
        }
        return changes;

        // The offset where 0-based line `line` starts (the end of the text for one past the last line).
        int OffsetOf(int line) => line < lineCount ? old.Start(line + 1) : oldText.Length;

        // The line a span starts on. At the very end of the text it is a new line after the last one, unless
        // the last line has no line ending, in which case new text joins that line.
        int FirstLine(int offset) =>
            offset < oldText.Length ? old.LineOf(offset) - 1
            : oldText.EndsWithNewline || lineCount == 0 ? lineCount : lineCount - 1;

        // One past the line a span ends on (always including the line its end offset falls in).
        int EndLine(int offset) => offset < oldText.Length ? old.LineOf(offset) : lineCount;
    }

    // In unified diffs an empty range is numbered by the line before it.
    private static int HeaderStart(int zeroBasedStart, int count) => count == 0 ? zeroBasedStart : zeroBasedStart + 1;

    private static void AppendLine(StringBuilder diff, char marker, string line)
    {
        string content = line.TrimEnd('\n').TrimEnd('\r');
        diff.Append(marker).Append(content).Append('\n');
        if (content.Length == line.Length)
            diff.Append("\\ No newline at end of file\n");
    }
}
