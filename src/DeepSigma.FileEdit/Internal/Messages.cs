namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// Small helpers for the wording of result messages, so every message counts, lists and quotes the same way and stays
/// short enough to show to a person or a model.
/// </summary>
internal static class Messages
{
    private const int MaxListed = 20;
    private const int MaxQuotedLines = 20;
    private const int MaxQuotedChars = 1000;

    /// <summary>"1 line", "3 lines".</summary>
    public static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    /// <summary>"4, 19, 40"; beyond 20 numbers, "1, 2, ... 20 and 5 more".</summary>
    public static string NumberList(IReadOnlyCollection<int> numbers) =>
        string.Join(", ", numbers.Take(MaxListed)) + (numbers.Count > MaxListed ? $" and {numbers.Count - MaxListed} more" : "");

    /// <summary>Lines to quote in a message, one per line, cut at 20 lines or 1,000 characters with a final "…".</summary>
    public static string Quote(IReadOnlyCollection<string> lines)
    {
        string text = string.Join('\n', lines.Take(MaxQuotedLines));
        bool cut = lines.Count > MaxQuotedLines;
        if (text.Length > MaxQuotedChars)
        {
            text = text[..MaxQuotedChars];
            cut = true;
        }
        return cut ? text + "\n…" : text;
    }
}
