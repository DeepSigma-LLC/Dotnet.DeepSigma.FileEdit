namespace DeepSigma.FileEdit.Test;

/// <summary>
/// The shared setup for editor tests: a fresh temp directory with an editor rooted in it (deleted after each test),
/// the test's cancellation token, and helpers for building text and asserting that a failed operation changed nothing.
/// </summary>
public abstract class FileEditTestBase : IDisposable
{
    protected static readonly EditOptions DryRun = new() { DryRun = true };

    protected TempDirectory Dir { get; } = new();

    protected FileEditor Editor => Dir.Editor;

    protected static CancellationToken Ct => TempDirectory.Ct;

    /// <summary>"1\n2\n...count\n", with the given line ending.</summary>
    protected static string Numbered(int count, string newline = "\n") =>
        string.Concat(Enumerable.Range(1, count).Select(i => $"{i}{newline}"));

    /// <summary>The text with LF line endings, whatever this source file was saved with.</summary>
    protected static string Lf(string text) => text.ReplaceLineEndings("\n");

    /// <summary>
    /// Runs an operation that must fail, and asserts its status, that its message contains
    /// <paramref name="messagePart"/>, and that nothing anywhere under the root changed.
    /// </summary>
    protected async Task<EditResult> AssertNothingChanges(Func<Task<EditResult>> operation, EditStatus status, string messagePart)
    {
        var before = Dir.Snapshot();

        var result = await operation();

        Assert.Equal(status, result.Status);
        Assert.Contains(messagePart, result.Message);
        Dir.AssertSnapshot(before);
        return result;
    }

    public void Dispose()
    {
        Dir.Dispose();
        GC.SuppressFinalize(this);
    }
}
