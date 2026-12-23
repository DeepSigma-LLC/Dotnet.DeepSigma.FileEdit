namespace DeepSigma.FileEdit.Test;

public sealed class PathTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private static CancellationToken Ct => TempDirectory.Ct;

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("sub/../../escape.txt")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task PathsNotStrictlyInsideRoot_AreInvalidEdit_AndNothingIsWritten(string path)
    {
        var create = await _dir.Editor.CreateAsync(path, "x", ct: Ct);
        var read = await _dir.Editor.ReadAsync(path, ct: Ct);

        Assert.Equal(EditStatus.InvalidEdit, create.Status);
        Assert.Equal(EditStatus.InvalidEdit, read.Status);
        Assert.False(File.Exists(Path.Combine(_dir.Root, "..", "escape.txt")));
    }

    [Fact]
    public async Task AbsolutePathOutsideRoot_IsInvalidEdit()
    {
        string outside = Path.Combine(Path.GetTempPath(), $"outside-{Guid.NewGuid():N}.txt");

        var result = await _dir.Editor.CreateAsync(outside, "x", ct: Ct);

        Assert.Equal(EditStatus.InvalidEdit, result.Status);
        Assert.False(File.Exists(outside));
    }

    [Fact]
    public async Task SiblingDirectoryWithRootAsPrefix_IsOutside()
    {
        // "<root>-evil" starts with the root's text but is not inside it.
        string sibling = _dir.Root + "-evil";

        var result = await _dir.Editor.CreateAsync(Path.Combine(sibling, "f.txt"), "x", ct: Ct);

        Assert.Equal(EditStatus.InvalidEdit, result.Status);
        Assert.False(Directory.Exists(sibling));
    }

    [Fact]
    public async Task AbsolutePathInsideRoot_IsAllowed_AndReportedRelative()
    {
        var result = await _dir.Editor.CreateAsync(_dir.Path(Path.Combine("sub", "f.txt")), "x", ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal("sub/f.txt", result.Path);
    }

    [Fact]
    public async Task DotSegmentsInsideRoot_AreNormalized()
    {
        var result = await _dir.Editor.CreateAsync("a/./b/../c.txt", "x", ct: Ct);

        Assert.Equal("a/c.txt", result.Path);
        Assert.True(File.Exists(_dir.Path(Path.Combine("a", "c.txt"))));
    }

    [Fact]
    public void MissingRoot_Throws()
    {
        Assert.Throws<DirectoryNotFoundException>(() => new FileEditor(Path.Combine(_dir.Root, "missing")));
    }

    [Fact]
    public async Task NullPath_Throws()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _dir.Editor.ReadAsync(null!, ct: Ct));
    }
}
