using DeepSigma.FileEdit.Internal;

namespace DeepSigma.FileEdit.Test;

public sealed class ConcurrencyTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private static CancellationToken Ct => TempDirectory.Ct;

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task ParallelOverwritesOfOneFile_AllSucceed_AndTheFileIsOneCompleteVersion()
    {
        _dir.WriteText("f.txt", "start\n");
        string[] versions = [.. Enumerable.Range(0, 40).Select(i => string.Concat(Enumerable.Repeat($"writer {i}\n", 200)))];

        var results = await Task.WhenAll(versions.Select(v =>
            Task.Run(() => _dir.Editor.OverwriteAsync("f.txt", v, ct: Ct), Ct)));

        Assert.All(results, r => Assert.Equal(EditStatus.Success, r.Status));
        Assert.Contains(_dir.ReadText("f.txt"), versions);
        Assert.False(PathLocks.IsTracked(_dir.Path("f.txt")));
        _dir.AssertNoTempFiles();
    }

    [Fact]
    public async Task ReadsDuringOverwrites_AlwaysSeeACompleteVersion()
    {
        string a = string.Concat(Enumerable.Repeat("aaaaaaaa\n", 5000));
        string b = string.Concat(Enumerable.Repeat("bbbbbbbb\n", 5000));
        _dir.WriteText("f.txt", a);

        var writer = Task.Run(async () =>
        {
            for (int i = 0; i < 30; i++)
                Assert.True((await _dir.Editor.OverwriteAsync("f.txt", i % 2 == 0 ? b : a, ct: Ct)).Succeeded);
        }, Ct);
        var reader = Task.Run(async () =>
        {
            while (!writer.IsCompleted)
            {
                var read = await _dir.Editor.ReadAsync("f.txt", ct: Ct);
                Assert.Equal(EditStatus.Success, read.Status);
                Assert.True(read.Content == a || read.Content == b, "Read a partially written file.");
            }
        }, Ct);

        await Task.WhenAll(writer, reader);
    }

    [Fact]
    public async Task ParallelEditsOfDifferentFiles_AllLand()
    {
        string[] names = [.. Enumerable.Range(0, 30).Select(i => $"dir{i % 3}/f{i}.txt")];

        var created = await Task.WhenAll(names.Select(n => Task.Run(() => _dir.Editor.CreateAsync(n, "v1\n", ct: Ct), Ct)));
        var overwritten = await Task.WhenAll(names.Select(n => Task.Run(() => _dir.Editor.OverwriteAsync(n, $"v2 {n}\n", ct: Ct), Ct)));

        Assert.All(created.Concat(overwritten), r => Assert.Equal(EditStatus.Success, r.Status));
        Assert.All(names, n => Assert.Equal($"v2 {n}\n", _dir.ReadText(n)));
        Assert.All(names, n => Assert.False(PathLocks.IsTracked(_dir.Path(n))));
        _dir.AssertNoTempFiles();
    }

    [Fact]
    public async Task Lock_SerializesTheSamePath()
    {
        string path = _dir.Path("same");
        var first = await PathLocks.AcquireAsync(path, Ct);

        var second = PathLocks.AcquireAsync(path, Ct).AsTask();
        await Task.Delay(50, Ct);
        Assert.False(second.IsCompleted);

        first.Dispose();
        (await second.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Dispose();
        Assert.False(PathLocks.IsTracked(path));
    }

    [Fact]
    public async Task Lock_DoesNotBlockOtherPaths()
    {
        using var held = await PathLocks.AcquireAsync(_dir.Path("one"), Ct);

        var other = PathLocks.AcquireAsync(_dir.Path("two"), Ct).AsTask();

        (await other.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Dispose();
    }

    [Fact]
    public async Task Lock_TreatsCaseVariantsAsOnePath_WhereTheFileSystemDoes()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), "Linux paths are case-sensitive.");
        var held = await PathLocks.AcquireAsync(_dir.Path("File.txt"), Ct);

        var variant = PathLocks.AcquireAsync(_dir.Path("FILE.TXT"), Ct).AsTask();
        await Task.Delay(50, Ct);

        Assert.False(variant.IsCompleted);
        held.Dispose();
        (await variant.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Dispose();
    }

    [Fact]
    public async Task Lock_CancelledWaiter_LeavesNoEntryBehind()
    {
        string path = _dir.Path("cancel");
        var held = await PathLocks.AcquireAsync(path, Ct);
        using var cts = new CancellationTokenSource();

        var waiter = PathLocks.AcquireAsync(path, cts.Token).AsTask();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);

        Assert.True(PathLocks.IsTracked(path)); // still held by the first owner
        held.Dispose();
        Assert.False(PathLocks.IsTracked(path));
    }

    [Fact]
    public async Task Locks_DoNotAccumulate_AfterManyDistinctPaths()
    {
        string[] paths = [.. Enumerable.Range(0, 500).Select(i => _dir.Path($"p{i}"))];

        await Task.WhenAll(paths.Select(async p =>
        {
            using (await PathLocks.AcquireAsync(p, Ct))
                await Task.Yield();
        }));

        Assert.All(paths, p => Assert.False(PathLocks.IsTracked(p)));
    }
}
