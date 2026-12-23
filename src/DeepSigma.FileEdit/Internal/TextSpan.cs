using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// Replace <paramref name="Length"/> characters at <paramref name="Start"/> of the original text with
/// <paramref name="NewText"/>. A zero length is an insertion. Every edit type is expressed as a list of these.
/// </summary>
internal readonly record struct TextSpan(int Start, int Length, string NewText)
{
    public int End => Start + Length;
}

/// <summary>What an edit wants to change, and how to describe it on success.</summary>
internal sealed record EditPlan(IReadOnlyList<TextSpan> Spans, string Message);

/// <summary>Either the plan for an edit, or the result explaining why it cannot be made.</summary>
internal union PlanOutcome(EditPlan, EditResult);

internal static class Spans
{
    /// <summary>
    /// The one function that applies edits. All spans refer to the original <paramref name="text"/>. They are
    /// sorted by position (insertions before a replacement at the same position; otherwise in the given order) and
    /// must not overlap: an insertion may sit at either edge of a replaced range but not inside it.
    /// </summary>
    /// <param name="text">The original text.</param>
    /// <param name="spans">The edits.</param>
    /// <param name="result">The edited text.</param>
    /// <param name="sorted">The spans in the order they were applied, for building a diff.</param>
    /// <param name="error">Why the spans could not be applied.</param>
    public static bool TryApply(string text, IReadOnlyList<TextSpan> spans, out string result, out TextSpan[] sorted,
        [NotNullWhen(false)] out string? error)
    {
        // OrderBy is stable, which keeps several insertions at one position in the caller's order.
        sorted = [.. spans.OrderBy(s => s.Start).ThenBy(s => s.Length == 0 ? 0 : 1)];
        result = text;

        for (int i = 0; i < sorted.Length; i++)
        {
            var span = sorted[i];
            if (span.Start < 0 || span.Length < 0 || span.End > text.Length)
            {
                error = $"An edit at offset {span.Start} (length {span.Length}) is outside the text (length {text.Length}).";
                return false;
            }
            if (i > 0 && span.Start < sorted[i - 1].End)
            {
                error = "Two edits overlap.";
                return false;
            }
        }

        var builder = new StringBuilder(text.Length + sorted.Sum(s => s.NewText.Length - s.Length));
        int position = 0;
        foreach (var span in sorted)
        {
            builder.Append(text, position, span.Start - position).Append(span.NewText);
            position = span.End;
        }
        result = builder.Append(text, position, text.Length - position).ToString();
        error = null;
        return true;
    }
}
