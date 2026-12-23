namespace DeepSigma.FileEdit.Test;

public sealed class CreateTests : FileEditTestBase
{
    [Theory]
    [InlineData("a\nb\n")]
    [InlineData("a\r\nb")]
    [InlineData("")]
    public async Task WritesUtf8WithoutBom_ExactlyAsGiven(string content)
    {
        var result = await Editor.CreateAsync("new.txt", content, ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        byte[] bytes = Dir.ReadBytes("new.txt");
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(content), bytes);
        Assert.Equal(TempDirectory.Sha256(bytes), result.Hash);
        Assert.Equal("new.txt", result.Path);
        Dir.AssertNoTempFiles();
    }

    [Fact]
    public async Task CreatesMissingParentDirectories()
    {
        var result = await Editor.CreateAsync("a/b/c.txt", "x", ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal("a/b/c.txt", result.Path);
        Assert.Equal("x", Dir.ReadText("a/b/c.txt"));
    }

    [Fact]
    public async Task ExistingFile_IsAlreadyExists_AndUnchanged()
    {
        Dir.WriteText("f.txt", "original\r\n");
        byte[] before = Dir.ReadBytes("f.txt");

        var result = await Editor.CreateAsync("f.txt", "new", ct: Ct);

        Assert.Equal(EditStatus.AlreadyExists, result.Status);
        Dir.AssertUnchanged("f.txt", before);
        Dir.AssertNoTempFiles();
    }

    [Fact]
    public async Task ExistingDirectory_IsAlreadyExists()
    {
        Directory.CreateDirectory(Dir.Path("sub"));

        var result = await Editor.CreateAsync("sub", "x", ct: Ct);

        Assert.Equal(EditStatus.AlreadyExists, result.Status);
    }

    [Fact]
    public async Task NulInContent_IsInvalidEdit_AndNothingIsCreated()
    {
        var result = await Editor.CreateAsync("f.txt", "a\0b", ct: Ct);

        Assert.Equal(EditStatus.InvalidEdit, result.Status);
        Assert.False(File.Exists(Dir.Path("f.txt")));
    }

    [Fact]
    public async Task UnpairedSurrogate_IsInvalidEdit_AndNothingIsCreated()
    {
        var result = await Editor.CreateAsync("f.txt", "a\uD800b", ct: Ct);

        Assert.Equal(EditStatus.InvalidEdit, result.Status);
        Assert.False(File.Exists(Dir.Path("f.txt")));
    }

    [Fact]
    public async Task OverSizeLimit_IsTooLarge_AndNothingIsCreated()
    {
        using var dir = new TempDirectory(maxFileBytes: 4);

        var result = await dir.Editor.CreateAsync("f.txt", "12345", ct: Ct);

        Assert.Equal(EditStatus.TooLarge, result.Status);
        Assert.False(File.Exists(dir.Path("f.txt")));
    }

    [Fact]
    public async Task ParallelCreatesOfOneFile_ExactlyOneSucceeds()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            Task.Run(() => Editor.CreateAsync("race.txt", $"writer {i}", ct: Ct), Ct)));

        var winner = Assert.Single(results, r => r.Status == EditStatus.Success);
        Assert.All(results.Where(r => r != winner), r => Assert.Equal(EditStatus.AlreadyExists, r.Status));
        Assert.Equal(winner.Hash, TempDirectory.Sha256(Dir.ReadBytes("race.txt")));
        Dir.AssertNoTempFiles();
    }

    [Fact]
    public async Task CancelledBeforeStart_Throws_AndNothingIsCreated()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Editor.CreateAsync("f.txt", "x", ct: cts.Token));

        Assert.False(File.Exists(Dir.Path("f.txt")));
        Dir.AssertNoTempFiles();
    }
}
