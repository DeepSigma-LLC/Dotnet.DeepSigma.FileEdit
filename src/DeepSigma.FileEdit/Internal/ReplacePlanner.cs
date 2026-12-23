namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// Plans an exact replace. Matching is exact, including whitespace, except that line endings are normalized:
/// "\r\n", "\r" and "\n" all match each other. Matches are found in a normalized copy of the text and mapped back
/// to offsets in the original, so the spans replace exactly the original characters.
/// </summary>
internal static class ReplacePlanner
{
    public static Outcome<EditPlan> Plan(RootedPath target, TextDocument document, string oldText, string newText, bool replaceAll)
    {
        var view = new NewlineNormalizedText(document.Text);
        string needle = oldText.NormalizeNewlines("\n");

        List<int> matches = [];
        for (int at = view.Text.IndexOf(needle, StringComparison.Ordinal); at >= 0;
             at = view.Text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
            matches.Add(at);

        if (matches.Count == 0)
            return EditResult.Fail(EditStatus.NoMatch, $"The text to replace was not found in '{target.RelativePath}'.", target);

        int[] lines = [.. matches.Select(m => document.Lines.LineOf(view.ToOriginal(m)))];
        if (matches.Count > 1 && !replaceAll)
            return EditResult.Fail(EditStatus.Ambiguous,
                $"The text to replace matches {matches.Count} times in '{target.RelativePath}', at lines {Messages.NumberList(lines)}. " +
                "Include more surrounding text to make it unique, or set replaceAll.", target);

        string replacement = newText.NormalizeNewlines(document.DominantNewline);
        TextSpan[] spans = [.. matches.Select(m =>
        {
            int start = view.ToOriginal(m);
            return new TextSpan(start, view.ToOriginal(m + needle.Length) - start, replacement);
        })];

        string message = matches.Count == 1
            ? $"Replaced 1 occurrence in '{target.RelativePath}' (line {lines[0]})."
            : $"Replaced {matches.Count} occurrences in '{target.RelativePath}' (lines {Messages.NumberList(lines)}).";
        return new EditPlan(spans, message);
    }
}
