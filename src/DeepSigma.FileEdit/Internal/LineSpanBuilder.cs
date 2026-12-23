using System.Text;

namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// A validated, non-overlapping change to whole lines. An empty range (<see cref="End"/> = <see cref="Start"/> - 1)
/// is an insert before line <see cref="Start"/>; no <see cref="Lines"/> is a delete; otherwise the range is replaced.
/// </summary>
/// <param name="Start">The first line affected (for an insert, the line inserted before).</param>
/// <param name="End">The last line affected, inclusive; Start - 1 for an insert.</param>
/// <param name="Lines">The new lines' text, without line endings.</param>
/// <param name="Order">Orders inserts at the same line (and names the edit in messages): the position in the batch.</param>
internal sealed record LineChange(int Start, int End, string[] Lines, int Order)
{
    public bool IsInsert => End < Start;
}

/// <summary>
/// Turns line changes into spans, shared by line edits and patches. Changes that touch the same or adjacent lines are
/// grouped into blocks, and each block becomes one span that rewrites exactly those lines. Grouping keeps the end of
/// the file simple: deleting or replacing through the last line can then drop or keep the final line ending in one place.
/// <para>
/// Line endings: new lines get the file's most common line ending, except that the last line a block writes keeps the
/// ending of the last original line it replaces. Untouched lines are never changed.
/// </para>
/// </summary>
internal static class LineSpanBuilder
{
    /// <param name="document">The file.</param>
    /// <param name="changes">The changes; validated and non-overlapping.</param>
    /// <param name="finalNewline">
    /// Whether the file must end with a line ending when a change reaches the end of the file. Null keeps the file's
    /// current state; patches set it from "\ No newline at end of file" markers.
    /// </param>
    public static TextSpan[] ToSpans(TextDocument document, IEnumerable<LineChange> changes, bool? finalNewline = null)
    {
        string newline = document.DominantNewline ?? "\n";
        return [.. Blocks(changes).Select(block => ToSpan(document.Lines, block, newline, finalNewline))];
    }

    /// <summary>
    /// Groups changes into blocks of touching lines, in file order. An insert before line N touches a range that starts
    /// at N or ends at N - 1; ranges touch when they are adjacent. Within a block, changes are in the order they apply:
    /// by line, inserts before a range at the same line, and otherwise by <see cref="LineChange.Order"/>.
    /// </summary>
    private static List<List<LineChange>> Blocks(IEnumerable<LineChange> changes)
    {
        var ordered = changes.OrderBy(c => c.Start).ThenBy(c => c.IsInsert ? 0 : 1).ThenBy(c => c.Order);
        List<List<LineChange>> blocks = [];
        int blockEnd = int.MinValue; // the last original line the current block covers
        foreach (var change in ordered)
        {
            if (blocks.Count > 0 && change.Start <= blockEnd + 1)
            {
                blocks[^1].Add(change);
                blockEnd = Math.Max(blockEnd, change.End);
            }
            else
            {
                blocks.Add([change]);
                blockEnd = change.End;
            }
        }
        return blocks;
    }

    private static TextSpan ToSpan(LineIndex old, List<LineChange> block, string newline, bool? finalNewline)
    {
        int first = block[0].Start;
        int last = block.Max(c => c.End); // < first when the block only inserts
        string[] lines = [.. block.SelectMany(c => c.Lines)];
        int length = old.Text.Length;

        if (last < first)
        {
            // Only inserts, before line `first`.
            if (first <= old.Count)
                return new TextSpan(old.Start(first), 0, Terminated(lines, newline, newline));

            // Appending. After a last line without a line ending, start with one so the new lines are separate.
            bool lastLineEnded = old.Count == 0 || old.Text.EndsWithNewline;
            string appended = string.Join(newline, lines) + (finalNewline ?? lastLineEnded ? newline : "");
            return new TextSpan(length, 0, lastLineEnded ? appended : newline + appended);
        }

        int start = old.Start(first);
        string lastEnding = old.Ending(last);
        if (last < old.Count)
            return new TextSpan(start, old.End(last) - start, Terminated(lines, newline, lastEnding));

        // The block runs through the last line, so it decides whether the file ends with a line ending.
        bool endWithNewline = finalNewline ?? lastEnding.Length > 0;
        if (lines.Length > 0)
            return new TextSpan(start, length - start,
                string.Join(newline, lines) + (endWithNewline ? (lastEnding.Length > 0 ? lastEnding : newline) : ""));
        if (first == 1 || endWithNewline)
            return new TextSpan(start, length - start, ""); // what remains ends with the previous line's own ending
        int previousContentEnd = old.ContentEnd(first - 1); // also remove the line ending before the block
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
}
