using DeepSigma.FileEdit.Internal;

namespace DeepSigma.FileEdit;

// Internal factories: the one place results are built, so their wording stays consistent.
public sealed partial record EditResult
{
    internal static EditResult Fail(EditStatus status, string message, RootedPath target) =>
        new(status, message) { Path = target.RelativePath };

    internal static EditResult Invalid(string message, RootedPath target) => Fail(EditStatus.InvalidEdit, message, target);

    /// <summary>For a path that could not be resolved, reported as the caller gave it.</summary>
    internal static EditResult InvalidPath(string message, string path) => new(EditStatus.InvalidEdit, message) { Path = path };

    internal static EditResult AlreadyExists(RootedPath target) =>
        Fail(EditStatus.AlreadyExists, $"'{target.RelativePath}' already exists.", target);

    internal static EditResult Stale(RootedPath target, string currentHash, string when) =>
        new(EditStatus.Stale, $"'{target.RelativePath}' has changed {when}; read it again before editing.", currentHash)
            { Path = target.RelativePath };

    internal static EditResult TooLarge(RootedPath target, long size, long maxBytes) =>
        Fail(EditStatus.TooLarge, $"'{target.RelativePath}' would be {size:N0} bytes; the limit is {maxBytes:N0}.", target);

    /// <param name="target">The file.</param>
    /// <param name="verb">What failed: "read", "recheck", "write" or "delete".</param>
    /// <param name="ex">The I/O exception, whose message is included.</param>
    internal static EditResult IoError(RootedPath target, string verb, Exception ex) =>
        Fail(EditStatus.IoError, $"Could not {verb} '{target.RelativePath}': {ex.Message}", target);
}
