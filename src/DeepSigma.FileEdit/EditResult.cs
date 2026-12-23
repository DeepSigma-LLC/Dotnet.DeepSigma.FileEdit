namespace DeepSigma.FileEdit;

/// <summary>
/// The result of a <see cref="FileEditor"/> operation. Expected failures are reported through
/// <see cref="Status"/>, never as exceptions; on any failure the file is unchanged.
/// </summary>
/// <param name="Status">What happened.</param>
/// <param name="Message">A short, human-readable explanation, suitable for showing to a user or an agent.</param>
/// <param name="Hash">
/// The lowercase hex SHA-256 of the whole file's bytes after the operation (for a read, of the file as read).
/// Pass it as an expected hash on the next edit to detect changes made in between. Null when the file could not be read.
/// </param>
/// <param name="Diff">A unified diff of the change. Only produced when it is needed (a dry run, or for a BeforeWrite callback).</param>
public sealed partial record EditResult(EditStatus Status, string Message, string? Hash = null, string? Diff = null)
{
    /// <summary>The file, relative to the editor's root, with '/' separators.</summary>
    public string? Path { get; init; }

    /// <summary><see cref="FileEditor.ReadAsync"/> only: the text that was read, with its original line endings.</summary>
    public string? Content { get; init; }

    /// <summary><see cref="FileEditor.ReadAsync"/> only: the number of lines in the whole file.</summary>
    public int? TotalLines { get; init; }

    /// <summary>Patches only: one result per file in the patch.</summary>
    public IReadOnlyList<EditResult> Files { get; init; } = [];

    /// <summary>True when <see cref="Status"/> is <see cref="EditStatus.Success"/>.</summary>
    public bool Succeeded => Status == EditStatus.Success;
}
