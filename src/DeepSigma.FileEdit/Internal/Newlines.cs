using System.Text;

namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// The one definition of a line ending, and every helper built on it. A line ends at "\r\n", "\n" or "\r", and at
/// nothing else. Deliberately not <see cref="string.ReplaceLineEndings()"/> or <c>EnumerateLines</c>:
/// those also break lines at form feed, NEL and the Unicode line and paragraph separators, so their line numbers
/// would disagree with the ones reads and edits use.
/// </summary>
internal static class Newlines
{
    /// <summary>The length of the line ending at <paramref name="index"/>: 2 for "\r\n", 1 for "\n" or "\r", else 0.</summary>
    internal static int EndingLengthAt(string text, int index) => text[index] switch
    {
        '\r' => index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1,
        '\n' => 1,
        _ => 0,
    };

    extension(string text)
    {
        /// <summary>Whether the text ends with a line ending. False for empty text.</summary>
        internal bool EndsWithNewline => text.Length > 0 && text[^1] is '\n' or '\r';

        /// <summary>Every line ending converted to <paramref name="newline"/>; unchanged when it is null.</summary>
        internal string NormalizeNewlines(string? newline)
        {
            if (newline is null || text.AsSpan().IndexOfAny('\r', '\n') < 0)
                return text;

            var builder = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                int ending = EndingLengthAt(text, i);
                if (ending == 0)
                {
                    builder.Append(text[i]);
                    continue;
                }
                builder.Append(newline);
                i += ending - 1;
            }
            return builder.ToString();
        }

        /// <summary>
        /// The most common line ending ("\r\n", "\n" or "\r"); on a tie, the one that appears first. Null when the
        /// text has none. Scans the whole text, so callers keep the result.
        /// </summary>
        internal string? FindDominantNewline()
        {
            int crlf = 0, lf = 0, cr = 0;
            string? first = null;
            for (int i = 0; i < text.Length; i++)
            {
                string? found = EndingLengthAt(text, i) switch
                {
                    2 => "\r\n",
                    1 => text[i] == '\n' ? "\n" : "\r",
                    _ => null,
                };
                switch (found)
                {
                    case "\r\n": crlf++; i++; break;
                    case "\n": lf++; break;
                    case "\r": cr++; break;
                }
                first ??= found;
            }

            int max = Math.Max(crlf, Math.Max(lf, cr));
            if (max == 0)
                return null;
            int CountOf(string newline) => newline switch { "\r\n" => crlf, "\n" => lf, _ => cr };
            return CountOf(first!) == max ? first : crlf == max ? "\r\n" : lf == max ? "\n" : "\r";
        }

        /// <summary>
        /// The text as line contents, for text a caller supplies as "whole lines": one trailing line ending is
        /// optional, so "a\n" and "a" are both ["a"], and "" is [""].
        /// </summary>
        internal string[] SplitIntoLines()
        {
            string body = text.EndsWithNewline ? text[..^EndingLengthBefore(text, text.Length)] : text;
            return body.NormalizeNewlines("\n").Split('\n');
        }

        /// <summary>The text's lines, each with its own line ending (the last may have none).</summary>
        internal string[] SplitLinesWithEndings()
        {
            var index = new LineIndex(text);
            var lines = new string[index.Count];
            for (int line = 1; line <= index.Count; line++)
                lines[line - 1] = index.Line(line);
            return lines;
        }
    }

    /// <summary>The length of the line ending that ends just before <paramref name="end"/> (0 if none).</summary>
    private static int EndingLengthBefore(string text, int end) =>
        end >= 2 && text[end - 2] == '\r' && text[end - 1] == '\n' ? 2
        : end >= 1 && text[end - 1] is '\n' or '\r' ? 1
        : 0;
}

/// <summary>
/// Where each line of a text starts, using the one line definition (<see cref="Newlines"/>). A final line ending
/// does not start a new, empty line: "" has 0 lines; "a" and "a\n" have 1; "a\nb" and "a\nb\n" have 2. Lines are
/// numbered from 1, as in reads, line edits and diffs.
/// </summary>
internal sealed class LineIndex
{
    private readonly int[] _starts;

    public LineIndex(string text)
    {
        Text = text;
        if (text.Length == 0)
        {
            _starts = [];
            return;
        }

        List<int> starts = [0];
        for (int i = 0; i < text.Length; i++)
        {
            int ending = Newlines.EndingLengthAt(text, i);
            if (ending == 0)
                continue;
            i += ending - 1;
            if (i + 1 < text.Length)
                starts.Add(i + 1);
        }
        _starts = [.. starts];
    }

    /// <summary>The indexed text.</summary>
    public string Text { get; }

    /// <summary>The number of lines.</summary>
    public int Count => _starts.Length;

    /// <summary>The line that contains <paramref name="offset"/>.</summary>
    public int LineOf(int offset)
    {
        int index = Array.BinarySearch(_starts, offset);
        return (index >= 0 ? index : ~index - 1) + 1;
    }

    /// <summary>The offset of the line's first character.</summary>
    public int Start(int line) => _starts[line - 1];

    /// <summary>The offset just past the line, including its line ending.</summary>
    public int End(int line) => line < _starts.Length ? _starts[line] : Text.Length;

    /// <summary>The offset just past the line's content, before its line ending.</summary>
    public int ContentEnd(int line)
    {
        int end = End(line);
        if (end > Start(line) && Text[end - 1] == '\n') end--;
        if (end > Start(line) && Text[end - 1] == '\r') end--;
        return end;
    }

    /// <summary>The line's text, without its line ending.</summary>
    public string Content(int line) => Text[Start(line)..ContentEnd(line)];

    /// <summary>The line's ending: "\r\n", "\n", "\r", or "" for a last line without one.</summary>
    public string Ending(int line) => Text[ContentEnd(line)..End(line)];

    /// <summary>The line's text, with its line ending.</summary>
    public string Line(int line) => Text[Start(line)..End(line)];

    /// <summary>Every line's content, without line endings.</summary>
    public string[] Contents() => [.. Enumerable.Range(1, Count).Select(Content)];
}

/// <summary>
/// A text with every "\r\n" and "\r" replaced by "\n", plus a map from each offset in it back to the original, so a
/// search that ignores line-ending differences can still edit the original characters. Free when the text has no '\r'.
/// </summary>
internal sealed class NewlineNormalizedText
{
    private readonly int[]? _toOriginal; // null: identical to the original

    public NewlineNormalizedText(string original)
    {
        if (!original.Contains('\r'))
        {
            Text = original;
            return;
        }

        var chars = new char[original.Length];
        var map = new int[original.Length + 1];
        int n = 0;
        for (int i = 0; i < original.Length; i++)
        {
            map[n] = i;
            int ending = Newlines.EndingLengthAt(original, i);
            chars[n++] = ending > 0 ? '\n' : original[i];
            if (ending > 0)
                i += ending - 1;
        }
        map[n] = original.Length;
        Text = new string(chars, 0, n);
        _toOriginal = map;
    }

    /// <summary>The normalized text.</summary>
    public string Text { get; }

    /// <summary>The original offset of normalized offset <paramref name="offset"/> (0 to Text.Length inclusive).</summary>
    public int ToOriginal(int offset) => _toOriginal?[offset] ?? offset;
}
