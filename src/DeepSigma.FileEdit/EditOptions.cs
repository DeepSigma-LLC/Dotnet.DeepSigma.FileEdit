namespace DeepSigma.FileEdit;

/// <summary>Options shared by every <see cref="FileEditor"/> edit.</summary>
public sealed record EditOptions
{
    internal static readonly EditOptions None = new();

    /// <summary>
    /// Check and prepare the edit, return its diff, but write nothing. <see cref="EditResult.Hash"/> is the file's
    /// current hash, so passing it as <see cref="ExpectedHash"/> when applying the edit for real guarantees the
    /// file has not changed since the dry run.
    /// </summary>
    public bool DryRun { get; init; }

    /// <summary>
    /// The hash (from an earlier <see cref="EditResult.Hash"/>) the file must still have. On a mismatch the edit
    /// returns <see cref="EditStatus.Stale"/> and writes nothing. Compared case-insensitively.
    /// Not supported for <see cref="FileEditor.CreateAsync"/>, where there is no file yet.
    /// </summary>
    public string? ExpectedHash { get; init; }

    /// <summary>
    /// Called with the prepared change (status Success, its message and diff, the file's current hash) just before
    /// it is written. Return false to cancel with <see cref="EditStatus.Rejected"/>. The file's lock is not held
    /// while this runs; afterwards the lock is taken again and, if the file changed in the meantime, the edit
    /// returns <see cref="EditStatus.Stale"/> instead of writing. Exceptions propagate and nothing is written.
    /// </summary>
    public Func<EditResult, CancellationToken, Task<bool>>? BeforeWrite { get; init; }
}
