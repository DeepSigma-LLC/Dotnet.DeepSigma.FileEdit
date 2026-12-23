namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// A prepared change to one file, ready to write. The set of cases is closed, so every switch over it must handle
/// create, modify and delete, and each case carries only the data it needs.
/// </summary>
/// <param name="Target">The file.</param>
/// <param name="OriginalHash">The file's hash when the change was prepared; null if it did not exist (a create).</param>
/// <param name="Preview">The result to show BeforeWrite or return for a dry run; once written, returned with the new hash.</param>
internal closed record PendingChange(RootedPath Target, string? OriginalHash, EditResult Preview);

/// <summary>Create a file that does not exist yet.</summary>
internal sealed record CreateFile(RootedPath Target, byte[] Bytes, string NewHash, EditResult Preview)
    : PendingChange(Target, null, Preview);

/// <summary>Replace an existing file's bytes, keeping its Unix mode.</summary>
internal sealed record ModifyFile(RootedPath Target, LoadedFile File, byte[] Bytes, string NewHash, EditResult Preview)
    : PendingChange(Target, File.Hash, Preview);

/// <summary>Delete an existing file.</summary>
internal sealed record DeleteFile(RootedPath Target, LoadedFile File, EditResult Preview)
    : PendingChange(Target, File.Hash, Preview);
