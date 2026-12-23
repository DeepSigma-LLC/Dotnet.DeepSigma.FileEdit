using System.Text;

namespace DeepSigma.FileEdit.Test;

public sealed class OverwriteTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private static CancellationToken Ct => TempDirectory.Ct;

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("old\r\nfile\r\n", "x\ny\n", "x\r\ny\r\n")]        // CRLF file: LF content becomes CRLF
    [InlineData("old\nfile\n", "x\r\ny\r\n", "x\ny\n")]            // LF file: CRLF content becomes LF
    [InlineData("old\rfile\r", "x\ny", "x\ry")]                    // CR file
    [InlineData("a\r\nb\r\nc\n", "x\ny\rz\r\n", "x\r\ny\r\nz\r\n")] // mixed: the most common ending wins
    [InlineData("a\nb\r\nc\r\n\n", "x\r\ny", "x\ny")]               // tie (2 LF, 2 CRLF): the first one wins
    [InlineData("no newline", "x\r\ny\n", "x\r\ny\n")]             // no endings to follow: content as given
    public async Task LineEndings_FollowTheFile(string original, string content, string expected)
    {
        _dir.WriteText("f.txt", original);

        var result = await _dir.Editor.OverwriteAsync("f.txt", content, ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal(expected, _dir.ReadText("f.txt"));
        Assert.Equal(TempDirectory.Sha256(_dir.ReadBytes("f.txt")), result.Hash);
        _dir.AssertNoTempFiles();
    }

    [Theory]
    [InlineData("a\nb\n", "x\ny", "x\ny")]
    [InlineData("a\nb", "x\ny\n", "x\ny\n")]
    public async Task FinalNewline_FollowsTheContent(string original, string content, string expected)
    {
        _dir.WriteText("f.txt", original);

        await _dir.Editor.OverwriteAsync("f.txt", content, ct: Ct);

        Assert.Equal(expected, _dir.ReadText("f.txt"));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    [InlineData("utf-32BE")]
    public async Task EncodingAndBom_ArePreserved(string encodingName)
    {
        var encoding = Encoding.GetEncoding(encodingName);
        _dir.WriteBytes("f.txt", [.. encoding.GetPreamble(), .. encoding.GetBytes("old\r\n")]);

        var result = await _dir.Editor.OverwriteAsync("f.txt", "naïve ✓\n", ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal([.. encoding.GetPreamble(), .. encoding.GetBytes("naïve ✓\r\n")], _dir.ReadBytes("f.txt"));
    }

    [Fact]
    public async Task Utf8WithoutBom_StaysWithoutBom()
    {
        _dir.WriteText("f.txt", "old\n");

        await _dir.Editor.OverwriteAsync("f.txt", "naïve\n", ct: Ct);

        Assert.Equal("naïve\n"u8.ToArray(), _dir.ReadBytes("f.txt"));
    }

    [Fact]
    public async Task UnixFileMode_IsPreserved()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not exist on Windows.");
            return;
        }
        _dir.WriteText("run.sh", "#!/bin/sh\n");
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead;
        File.SetUnixFileMode(_dir.Path("run.sh"), mode);

        await _dir.Editor.OverwriteAsync("run.sh", "#!/bin/sh\necho hi\n", ct: Ct);

        Assert.Equal(mode, File.GetUnixFileMode(_dir.Path("run.sh")));
    }

    [Fact]
    public async Task SameContent_IsSuccess_WithoutWriting()
    {
        _dir.WriteText("f.txt", "same\r\n");
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(_dir.Path("f.txt"), stamp);

        var result = await _dir.Editor.OverwriteAsync("f.txt", "same\n", ct: Ct); // becomes CRLF: identical bytes

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Contains("No changes", result.Message);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(_dir.Path("f.txt")));
        Assert.Equal(TempDirectory.Sha256(_dir.ReadBytes("f.txt")), result.Hash);
    }

    [Fact]
    public async Task Missing_IsNotFound_AndNothingIsCreated()
    {
        var result = await _dir.Editor.OverwriteAsync("f.txt", "x", ct: Ct);

        Assert.Equal(EditStatus.NotFound, result.Status);
        Assert.False(File.Exists(_dir.Path("f.txt")));
    }

    [Fact]
    public async Task Binary_IsUnsupported_AndUnchanged()
    {
        byte[] before = [0x89, 0x50, 0x4E, 0x47, 0x00, 0x01];
        _dir.WriteBytes("f.png", before);

        var result = await _dir.Editor.OverwriteAsync("f.png", "x", ct: Ct);

        Assert.Equal(EditStatus.Unsupported, result.Status);
        _dir.AssertUnchanged("f.png", before);
    }

    [Fact]
    public async Task InvalidUtf8_IsUnsupported_AndUnchanged()
    {
        byte[] before = [0x63, 0x61, 0x66, 0xE9, 0x0A];
        _dir.WriteBytes("f.txt", before);

        var result = await _dir.Editor.OverwriteAsync("f.txt", "x", ct: Ct);

        Assert.Equal(EditStatus.Unsupported, result.Status);
        _dir.AssertUnchanged("f.txt", before);
    }

    [Fact]
    public async Task InvalidUtf16_IsUnsupported_AndUnchanged()
    {
        byte[] before = [0xFF, 0xFE, 0x00, 0xD8, 0x41, 0x00]; // BOM, then an unpaired high surrogate
        _dir.WriteBytes("f.txt", before);

        var result = await _dir.Editor.OverwriteAsync("f.txt", "x", ct: Ct);

        Assert.Equal(EditStatus.Unsupported, result.Status);
        _dir.AssertUnchanged("f.txt", before);
    }

    [Fact]
    public async Task ResultOverSizeLimit_IsTooLarge_AndUnchanged()
    {
        using var dir = new TempDirectory(maxFileBytes: 8);
        dir.WriteText("f.txt", "small\n");
        byte[] before = dir.ReadBytes("f.txt");

        var result = await dir.Editor.OverwriteAsync("f.txt", "much too large\n", ct: Ct);

        Assert.Equal(EditStatus.TooLarge, result.Status);
        dir.AssertUnchanged("f.txt", before);
        dir.AssertNoTempFiles();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidContent_IsInvalidEdit_AndUnchanged(bool unpairedSurrogate)
    {
        // Built in code: attribute arguments cannot carry an unpaired surrogate intact.
        string content = unpairedSurrogate ? "a" + (char)0xDC00 + "b" : "a\0b";
        _dir.WriteText("f.txt", "keep\n");
        byte[] before = _dir.ReadBytes("f.txt");

        var result = await _dir.Editor.OverwriteAsync("f.txt", content, ct: Ct);

        Assert.Equal(EditStatus.InvalidEdit, result.Status);
        _dir.AssertUnchanged("f.txt", before);
    }

    [Fact]
    public async Task ReadOnlyFile_IsIoError_AndUnchanged()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The read-only attribute only blocks replacement on Windows.");
        _dir.WriteText("f.txt", "keep\n");
        byte[] before = _dir.ReadBytes("f.txt");
        File.SetAttributes(_dir.Path("f.txt"), FileAttributes.ReadOnly);
        try
        {
            var result = await _dir.Editor.OverwriteAsync("f.txt", "new\n", ct: Ct);

            Assert.Equal(EditStatus.IoError, result.Status);
            _dir.AssertUnchanged("f.txt", before);
            _dir.AssertNoTempFiles();
        }
        finally
        {
            File.SetAttributes(_dir.Path("f.txt"), FileAttributes.Normal);
        }
    }
}
