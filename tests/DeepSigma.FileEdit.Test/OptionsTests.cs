namespace DeepSigma.FileEdit.Test;

public sealed class OptionsTests : FileEditTestBase
{
    // ---- DryRun ----

    [Fact]
    public async Task DryRun_Replace_ReturnsDiffAndCurrentHash_AndWritesNothing()
    {
        Dir.WriteText("f.txt", "a\nb\n");
        byte[] before = Dir.ReadBytes("f.txt");

        var result = await Editor.ReplaceAsync("f.txt", "b", "B", options: DryRun, ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.StartsWith("Dry run", result.Message);
        Assert.Equal("--- a/f.txt\n+++ b/f.txt\n@@ -1,2 +1,2 @@\n a\n-b\n+B\n", result.Diff);
        Assert.Equal(TempDirectory.Sha256(before), result.Hash);
        Dir.AssertUnchanged("f.txt", before);
        Dir.AssertNoTempFiles();
    }

    [Fact]
    public async Task DryRun_Overwrite_WritesNothing()
    {
        Dir.WriteText("f.txt", "a\n");
        byte[] before = Dir.ReadBytes("f.txt");

        var result = await Editor.OverwriteAsync("f.txt", "b\n", DryRun, Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.NotEmpty(result.Diff!);
        Dir.AssertUnchanged("f.txt", before);
    }

    [Fact]
    public async Task DryRun_Create_CreatesNothing()
    {
        var result = await Editor.CreateAsync("a/new.txt", "x\n", DryRun, Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Null(result.Hash);
        Assert.Equal("--- /dev/null\n+++ b/a/new.txt\n@@ -0,0 +1,1 @@\n+x\n", result.Diff);
        Assert.False(Directory.Exists(Dir.Path("a")));
    }

    [Fact]
    public async Task DryRun_StillReportsFailures()
    {
        Dir.WriteText("f.txt", "a\na\n");

        var result = await Editor.ReplaceAsync("f.txt", "a", "b", options: DryRun, ct: Ct);

        Assert.Equal(EditStatus.Ambiguous, result.Status);
        Assert.Null(result.Diff);
    }

    [Fact]
    public async Task DryRun_NoChange_HasEmptyDiff()
    {
        Dir.WriteText("f.txt", "a\n");

        var result = await Editor.ReplaceAsync("f.txt", "a", "a", options: DryRun, ct: Ct);

        Assert.Equal(("", EditStatus.Success), (result.Diff, result.Status));
    }

    [Fact]
    public async Task DryRunThenApply_WithItsHash_Succeeds()
    {
        Dir.WriteText("f.txt", "a\n");
        var preview = await Editor.ReplaceAsync("f.txt", "a", "b", options: DryRun, ct: Ct);

        var applied = await Editor.ReplaceAsync("f.txt", "a", "b", options: new() { ExpectedHash = preview.Hash }, ct: Ct);

        Assert.Equal(EditStatus.Success, applied.Status);
        Assert.Equal("b\n", Dir.ReadText("f.txt"));
    }

    // ---- ExpectedHash ----

    [Fact]
    public async Task ExpectedHash_Matching_Writes_AndChainsToTheNextEdit()
    {
        Dir.WriteText("f.txt", "1\n");
        var read = await Editor.ReadAsync("f.txt", ct: Ct);

        var first = await Editor.ReplaceAsync("f.txt", "1", "2", options: new() { ExpectedHash = read.Hash }, ct: Ct);
        var second = await Editor.ReplaceAsync("f.txt", "2", "3", options: new() { ExpectedHash = first.Hash }, ct: Ct);

        Assert.Equal(EditStatus.Success, second.Status);
        Assert.Equal("3\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task ExpectedHash_IsCaseInsensitive()
    {
        Dir.WriteText("f.txt", "1\n");
        string hash = TempDirectory.Sha256(Dir.ReadBytes("f.txt")).ToUpperInvariant();

        var result = await Editor.OverwriteAsync("f.txt", "2\n", new() { ExpectedHash = hash }, Ct);

        Assert.Equal(EditStatus.Success, result.Status);
    }

    [Fact]
    public async Task ExpectedHash_Mismatch_IsStale_WithCurrentHash_AndUnchanged()
    {
        Dir.WriteText("f.txt", "original\n");
        var read = await Editor.ReadAsync("f.txt", ct: Ct);
        Dir.WriteText("f.txt", "changed elsewhere\n");
        byte[] before = Dir.ReadBytes("f.txt");

        var result = await Editor.ReplaceAsync("f.txt", "changed", "x", options: new() { ExpectedHash = read.Hash }, ct: Ct);

        Assert.Equal(EditStatus.Stale, result.Status);
        Assert.Equal(TempDirectory.Sha256(before), result.Hash);
        Dir.AssertUnchanged("f.txt", before);
    }

    [Fact]
    public async Task ExpectedHash_IsCheckedBeforeMatching()
    {
        Dir.WriteText("f.txt", "a\n");

        var result = await Editor.ReplaceAsync("f.txt", "not there", "x", options: new() { ExpectedHash = "deadbeef" }, ct: Ct);

        Assert.Equal(EditStatus.Stale, result.Status); // the real explanation, rather than NoMatch
    }

    [Fact]
    public async Task ExpectedHash_OnCreate_IsInvalidEdit()
    {
        var result = await Editor.CreateAsync("f.txt", "x", new() { ExpectedHash = "abc" }, Ct);

        Assert.Equal(EditStatus.InvalidEdit, result.Status);
        Assert.False(File.Exists(Dir.Path("f.txt")));
    }

    // ---- BeforeWrite ----

    [Fact]
    public async Task BeforeWrite_Approving_Writes_AndSeesThePreview()
    {
        Dir.WriteText("f.txt", "a\nb\n");
        string originalHash = TempDirectory.Sha256(Dir.ReadBytes("f.txt"));
        EditResult? seen = null;

        var result = await Editor.ReplaceAsync("f.txt", "b", "B",
            options: new() { BeforeWrite = (preview, _) => { seen = preview; return Task.FromResult(true); } }, ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.NotNull(seen);
        Assert.Equal(EditStatus.Success, seen.Status);
        Assert.Equal(originalHash, seen.Hash);
        Assert.Contains("+B", seen.Diff);
        Assert.Equal(seen.Diff, result.Diff);
        Assert.Equal(TempDirectory.Sha256(Dir.ReadBytes("f.txt")), result.Hash);
        Assert.Equal("a\nB\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task BeforeWrite_Declining_IsRejected_AndUnchanged()
    {
        Dir.WriteText("f.txt", "a\n");
        byte[] before = Dir.ReadBytes("f.txt");

        var result = await Editor.OverwriteAsync("f.txt", "b\n",
            new() { BeforeWrite = (_, _) => Task.FromResult(false) }, Ct);

        Assert.Equal(EditStatus.Rejected, result.Status);
        Assert.NotNull(result.Diff);
        Dir.AssertUnchanged("f.txt", before);
        Dir.AssertNoTempFiles();
    }

    [Fact]
    public async Task BeforeWrite_FileChangedMeanwhile_IsStale_AndKeepsTheOtherChange()
    {
        Dir.WriteText("f.txt", "a\n");

        var result = await Editor.ReplaceAsync("f.txt", "a", "mine",
            options: new() { BeforeWrite = (_, _) => { Dir.WriteText("f.txt", "theirs\n"); return Task.FromResult(true); } }, ct: Ct);

        Assert.Equal(EditStatus.Stale, result.Status);
        Assert.Equal("theirs\n", Dir.ReadText("f.txt"));
        Assert.Equal(TempDirectory.Sha256(Dir.ReadBytes("f.txt")), result.Hash);
    }

    [Fact]
    public async Task BeforeWrite_FileDeletedMeanwhile_IsNotFound()
    {
        Dir.WriteText("f.txt", "a\n");

        var result = await Editor.ReplaceAsync("f.txt", "a", "b",
            options: new() { BeforeWrite = (_, _) => { File.Delete(Dir.Path("f.txt")); return Task.FromResult(true); } }, ct: Ct);

        Assert.Equal(EditStatus.NotFound, result.Status);
        Assert.False(File.Exists(Dir.Path("f.txt")));
    }

    [Fact]
    public async Task BeforeWrite_OnCreate_FileCreatedMeanwhile_IsAlreadyExists()
    {
        var result = await Editor.CreateAsync("f.txt", "mine",
            new() { BeforeWrite = (_, _) => { Dir.WriteText("f.txt", "theirs"); return Task.FromResult(true); } }, Ct);

        Assert.Equal(EditStatus.AlreadyExists, result.Status);
        Assert.Equal("theirs", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task BeforeWrite_RunsWithoutTheLock()
    {
        Dir.WriteText("f.txt", "a\n");

        // Reading the same file inside the callback would deadlock if the lock were held.
        var edit = Editor.ReplaceAsync("f.txt", "a", "b", options: new()
        {
            BeforeWrite = async (_, ct) => (await Editor.ReadAsync("f.txt", ct: ct)).Content == "a\n",
        }, ct: Ct);

        var result = await edit.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal("b\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task BeforeWrite_Throwing_Propagates_AndUnchanged_AndReleasesTheLock()
    {
        Dir.WriteText("f.txt", "a\n");
        byte[] before = Dir.ReadBytes("f.txt");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Editor.ReplaceAsync("f.txt", "a", "b",
            options: new() { BeforeWrite = (_, _) => throw new InvalidOperationException("boom") }, ct: Ct));

        Dir.AssertUnchanged("f.txt", before);
        var next = await Editor.ReplaceAsync("f.txt", "a", "c", ct: Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(EditStatus.Success, next.Status);
    }

    [Fact]
    public async Task BeforeWrite_IsNotCalled_ForDryRuns_Failures_OrNoChanges()
    {
        Dir.WriteText("f.txt", "a\n");
        int calls = 0;
        Func<EditResult, CancellationToken, Task<bool>> count = (_, _) => { calls++; return Task.FromResult(true); };

        await Editor.ReplaceAsync("f.txt", "a", "b", options: new() { DryRun = true, BeforeWrite = count }, ct: Ct);
        await Editor.ReplaceAsync("f.txt", "zzz", "b", options: new() { BeforeWrite = count }, ct: Ct);
        await Editor.ReplaceAsync("f.txt", "a", "a", options: new() { BeforeWrite = count }, ct: Ct);

        Assert.Equal(0, calls);
        Assert.Equal("a\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task BeforeWrite_ParallelEdits_EachRecheckAndNoneIsLost()
    {
        // Approvals run concurrently without the lock; every edit that gets through must have seen the latest file,
        // and every edit that lost the race must report Stale rather than overwrite.
        Dir.WriteText("f.txt", "END\n");
        var options = new EditOptions { BeforeWrite = async (_, ct) => { await Task.Delay(5, ct); return true; } };

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            Task.Run(() => Editor.ReplaceAsync("f.txt", "END", $"line {i}\nEND", options: options, ct: Ct), Ct)));

        string text = Dir.ReadText("f.txt");
        var succeeded = results.Where(r => r.Succeeded).ToArray();
        Assert.NotEmpty(succeeded);
        Assert.All(results.Where(r => !r.Succeeded), r => Assert.Equal(EditStatus.Stale, r.Status));
        Assert.Equal(succeeded.Length + 1, text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task BeforeWrite_FileLockedDuringTheRecheck_IsIoError_AndUnchanged()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Uses a Windows exclusive file lock to make the recheck's read fail.");
        Dir.WriteText("f.txt", "a\n");
        byte[] before = Dir.ReadBytes("f.txt");
        FileStream? held = null;
        try
        {
            // Another process takes the file exclusively while the change waits for approval.
            var result = await Editor.ReplaceAsync("f.txt", "a", "b", options: new()
            {
                BeforeWrite = (_, _) =>
                {
                    held = new FileStream(Dir.Path("f.txt"), FileMode.Open, FileAccess.Read, FileShare.None);
                    return Task.FromResult(true);
                },
            }, ct: Ct);

            Assert.Equal(EditStatus.IoError, result.Status);
            Assert.Contains("Could not recheck 'f.txt'", result.Message);
        }
        finally
        {
            held?.Dispose();
        }
        Dir.AssertUnchanged("f.txt", before);
        Dir.AssertNoTempFiles();
    }
}
