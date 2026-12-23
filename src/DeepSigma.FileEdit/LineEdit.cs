namespace DeepSigma.FileEdit;

/// <summary>
/// One edit in a <see cref="FileEditor.EditLinesAsync"/> batch. Line numbers are 1-based and inclusive, and every
/// number in a batch refers to the file as it was before the batch, never to the result of an earlier edit.
/// <para>
/// From C#, use the <see cref="Insert"/>, <see cref="Replace"/> and <see cref="Delete"/> factories. From JSON (for
/// example an agent's tool call), the record deserializes directly with web defaults and string enums:
/// <c>{"kind":"replace","startLine":10,"endLine":12,"text":"…","expectedText":"…"}</c>. Either way, the batch is
/// validated when applied, and an invalid edit returns <see cref="EditStatus.InvalidEdit"/>.
/// </para>
/// </summary>
/// <param name="Kind">What the edit does.</param>
/// <param name="StartLine">For Insert, the line to insert before (one past the last line appends). Otherwise the first line affected.</param>
/// <param name="EndLine">The last line affected, for Replace and Delete. Null means the same as <paramref name="StartLine"/>. Not used by Insert.</param>
/// <param name="Text">
/// The new lines, for Insert and Replace. Treated as whole lines: one trailing line ending is optional, and line
/// endings are converted to the file's own. "" is one empty line; to remove lines, use Delete.
/// </param>
/// <param name="ExpectedText">
/// Optional, for Replace and Delete: the text the lines must currently have, compared exactly except for line
/// endings (a trailing line ending is optional). A mismatch returns <see cref="EditStatus.NoMatch"/> with the
/// lines' actual text, and nothing in the batch is applied.
/// </param>
public sealed record LineEdit(LineEditKind Kind, int StartLine, int? EndLine = null, string? Text = null, string? ExpectedText = null)
{
    /// <summary>Inserts <paramref name="text"/> as new lines before <paramref name="beforeLine"/>.</summary>
    /// <param name="beforeLine">The line to insert before; one past the last line appends to the end of the file.</param>
    /// <param name="text">The lines to insert.</param>
    public static LineEdit Insert(int beforeLine, string text) =>
        new(LineEditKind.Insert, beforeLine, Text: text ?? throw new ArgumentNullException(nameof(text)));

    /// <summary>Replaces lines <paramref name="startLine"/> through <paramref name="endLine"/> with <paramref name="text"/>.</summary>
    /// <param name="startLine">The first line to replace.</param>
    /// <param name="endLine">The last line to replace (inclusive).</param>
    /// <param name="text">The replacement lines.</param>
    /// <param name="expectedText">If given, the text those lines must currently have.</param>
    public static LineEdit Replace(int startLine, int endLine, string text, string? expectedText = null) =>
        new(LineEditKind.Replace, startLine, endLine, text ?? throw new ArgumentNullException(nameof(text)), expectedText);

    /// <summary>Deletes lines <paramref name="startLine"/> through <paramref name="endLine"/>.</summary>
    /// <param name="startLine">The first line to delete.</param>
    /// <param name="endLine">The last line to delete (inclusive).</param>
    /// <param name="expectedText">If given, the text those lines must currently have.</param>
    public static LineEdit Delete(int startLine, int endLine, string? expectedText = null) =>
        new(LineEditKind.Delete, startLine, endLine, ExpectedText: expectedText);
}
