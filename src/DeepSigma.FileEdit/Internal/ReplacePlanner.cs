namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// Plans an exact replace. Matching is exact, including whitespace, except that line endings are normalized:
/// "\r\n", "\r" and "\n" all match each other. Matches are found in a normalized copy of the text and mapped back
/// to offsets in the original, so the spans replace exactly the original characters.
/// </summary>
internal static class ReplacePlanner
{
    private const int MaxListedLines = 20;

    public static PlanOutcome Plan(RootedPath target, TextDocument document, string oldText, string newText, bool replaceAll)
    {
        var view = new NewlineNormalizedView(document.Text);
        string needle = TextDocument.NormalizeNewlines(oldText, "\n");

        List<int> matches = [];
        for (int at = view.Text.IndexOf(needle, StringComparison.Ordinal); at >= 0;
             at = view.Text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
            matches.Add(at);

        if (matches.Count == 0)
            return FileStore.Fail(EditStatus.NoMatch, $"The text to replace was not found in '{target.RelativePath}'.", target);

        int[] lines = [.. matches.Select(m => document.LineOf(view.ToOriginal(m)))];
        if (matches.Count > 1 && !replaceAll)
            return FileStore.Fail(EditStatus.Ambiguous,
                $"The text to replace matches {matches.Count} times in '{target.RelativePath}', at lines {ListLines(lines)}. " +
                "Include more surrounding text to make it unique, or set replaceAll.", target);

        string replacement = TextDocument.NormalizeNewlines(newText, document.DominantNewline);
        TextSpan[] spans = [.. matches.Select(m =>
        {
            int start = view.ToOriginal(m);
            return new TextSpan(start, view.ToOriginal(m + needle.Length) - start, replacement);
        })];

        string message = matches.Count == 1
            ? $"Replaced 1 occurrence in '{target.RelativePath}' (line {lines[0]})."
            : $"Replaced {matches.Count} occurrences in '{target.RelativePath}' (lines {ListLines(lines)}).";
        return new EditPlan(spans, message);
    }

    private static string ListLines(int[] lines) =>
        lines.Length <= MaxListedLines
            ? string.Join(", ", lines)
            : $"{string.Join(", ", lines.Take(MaxListedLines))} and {lines.Length - MaxListedLines} more";

    /// <summary>
    /// The text with every "\r\n" and "\r" replaced by "\n", plus a map from each offset in that text back to the
    /// original. Free when the text has no '\r'.
    /// </summary>
    private sealed class NewlineNormalizedView
    {
        private readonly int[]? _toOriginal; // null: identical to the original

        public NewlineNormalizedView(string original)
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
                if (original[i] == '\r')
                {
                    chars[n++] = '\n';
                    if (i + 1 < original.Length && original[i + 1] == '\n')
                        i++;
                }
                else
                {
                    chars[n++] = original[i];
                }
            }
            map[n] = original.Length;
            Text = new string(chars, 0, n);
            _toOriginal = map;
        }

        public string Text { get; }

        /// <summary>The original offset of normalized offset <paramref name="offset"/> (0 to Text.Length inclusive).</summary>
        public int ToOriginal(int offset) => _toOriginal?[offset] ?? offset;
    }
}
