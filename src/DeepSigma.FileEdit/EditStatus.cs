namespace DeepSigma.FileEdit;

/// <summary>
/// The outcome of a <see cref="FileEditor"/> operation. Every value except <see cref="Success"/> is an
/// expected failure: the file was left unchanged and <see cref="EditResult.Message"/> says why.
/// </summary>
public enum EditStatus
{
    /// <summary>The operation completed (or, in a dry run, would complete).</summary>
    Success,

    /// <summary>The file does not exist.</summary>
    NotFound,

    /// <summary>The file to create already exists.</summary>
    AlreadyExists,

    /// <summary>The text, patch context or expected lines were not found in the file.</summary>
    NoMatch,

    /// <summary>The text or patch context matched more than once; the message lists where.</summary>
    Ambiguous,

    /// <summary>The file changed since its hash was taken.</summary>
    Stale,

    /// <summary>The BeforeWrite callback declined the change.</summary>
    Rejected,

    /// <summary>The request itself is invalid: a bad path, line range, overlapping edits or a malformed patch.</summary>
    InvalidEdit,

    /// <summary>The file is binary or is not valid text in a supported encoding (UTF-8, UTF-16, UTF-32).</summary>
    Unsupported,

    /// <summary>The file, or the result of the edit, is larger than the editor's size limit.</summary>
    TooLarge,

    /// <summary>The file system refused the operation (for example, access denied or the file is in use).</summary>
    IoError,

    /// <summary>Patches only: this file was valid but was not written because another file in the patch failed.</summary>
    Skipped,
}
