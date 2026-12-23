using System.Text;

namespace DeepSigma.FileEdit.Test;

public sealed class ReadTests : FileEditTestBase
{
    [Theory]
    [InlineData("a\nb\nc\n")]
    [InlineData("a\r\nb\r\nc\r\n")]
    [InlineData("a\rb\rc\r")]
    [InlineData("a\r\nb\nc\r")]
    [InlineData("a\nb\nc")]
    public async Task WholeFile_ReturnsExactText_AndWholeFileHash(string text)
    {
        Dir.WriteText("f.txt", text);

        var result = await Editor.ReadAsync("f.txt", ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal(text, result.Content);
        Assert.Equal(3, result.TotalLines);
        Assert.Equal(TempDirectory.Sha256(Dir.ReadBytes("f.txt")), result.Hash);
        Assert.Equal("f.txt", result.Path);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("a", 1)]
    [InlineData("a\n", 1)]
    [InlineData("\n", 1)]
    [InlineData("\n\n", 2)]
    [InlineData("a\nb", 2)]
    [InlineData("a\r\n\r\nb\r\n", 3)]
    [InlineData("a\r\rb", 3)]
    public async Task TotalLines_FollowsTheLineDefinition(string text, int expected)
    {
        Dir.WriteText("f.txt", text);

        var result = await Editor.ReadAsync("f.txt", ct: Ct);

        Assert.Equal(expected, result.TotalLines);
    }

    [Theory]
    [InlineData("1\n2\n3\n4\n5\n", "2\n3\n4\n")]
    [InlineData("1\r\n2\r\n3\r\n4\r\n5\r\n", "2\r\n3\r\n4\r\n")]
    [InlineData("1\n2\r\n3\r4\n5", "2\r\n3\r4\n")]
    public async Task Range_ReturnsThoseLines_WithOriginalEndings(string text, string expected)
    {
        Dir.WriteText("f.txt", text);

        var result = await Editor.ReadAsync("f.txt", 2, 4, Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal(expected, result.Content);
        Assert.Equal(5, result.TotalLines);
        Assert.Equal(TempDirectory.Sha256(Dir.ReadBytes("f.txt")), result.Hash); // whole file, not the range
    }

    [Fact]
    public async Task Range_EndPastEnd_IsClamped()
    {
        Dir.WriteText("f.txt", "1\n2\n3");

        var result = await Editor.ReadAsync("f.txt", 2, 200, Ct);

        Assert.Equal("2\n3", result.Content);
        Assert.Contains("2-3 of 3", result.Message);
    }

    [Fact]
    public async Task Range_OnlyStart_ReadsToEnd()
    {
        Dir.WriteText("f.txt", "1\n2\n3\n");

        var result = await Editor.ReadAsync("f.txt", startLine: 3, ct: Ct);

        Assert.Equal("3\n", result.Content);
    }

    [Fact]
    public async Task Range_OnlyEnd_ReadsFromStart()
    {
        Dir.WriteText("f.txt", "1\n2\n3\n");

        var result = await Editor.ReadAsync("f.txt", endLine: 1, ct: Ct);

        Assert.Equal("1\n", result.Content);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(-1, 2)]
    [InlineData(3, 2)]
    [InlineData(4, null)]
    [InlineData(null, 0)]
    public async Task InvalidRange_IsInvalidEdit(int? start, int? end)
    {
        Dir.WriteText("f.txt", "1\n2\n3\n");

        var result = await Editor.ReadAsync("f.txt", start, end, Ct);

        Assert.Equal(EditStatus.InvalidEdit, result.Status);
        Assert.Null(result.Content);
    }

    [Fact]
    public async Task EmptyFile_ReadsAsEmpty_WithOrWithoutRange()
    {
        Dir.WriteText("f.txt", "");

        var whole = await Editor.ReadAsync("f.txt", ct: Ct);
        var range = await Editor.ReadAsync("f.txt", 1, 10, Ct);

        Assert.Equal(("", 0), (whole.Content, whole.TotalLines));
        Assert.Equal(("", 0), (range.Content, range.TotalLines));
        Assert.Equal(EditStatus.InvalidEdit, (await Editor.ReadAsync("f.txt", 2, ct: Ct)).Status);
    }

    [Fact]
    public async Task Utf8Bom_IsNotPartOfContent()
    {
        Dir.WriteBytes("f.txt", [0xEF, 0xBB, 0xBF, .. "hi\n"u8]);

        var result = await Editor.ReadAsync("f.txt", ct: Ct);

        Assert.Equal("hi\n", result.Content);
    }

    [Theory]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    [InlineData("utf-32BE")]
    public async Task BomEncodings_AreDecoded(string encodingName)
    {
        var encoding = Encoding.GetEncoding(encodingName);
        Dir.WriteBytes("f.txt", [.. encoding.GetPreamble(), .. encoding.GetBytes("héllo\r\nwörld\r\n")]);

        var result = await Editor.ReadAsync("f.txt", 2, 2, Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal("wörld\r\n", result.Content);
    }

    [Fact]
    public async Task Binary_IsUnsupported()
    {
        Dir.WriteBytes("f.bin", [0x41, 0x00, 0x42]);

        var result = await Editor.ReadAsync("f.bin", ct: Ct);

        Assert.Equal(EditStatus.Unsupported, result.Status);
        Assert.Contains("binary", result.Message);
        Assert.Null(result.Content);
    }

    [Fact]
    public async Task InvalidUtf8_IsUnsupported()
    {
        Dir.WriteBytes("f.txt", [0x63, 0x61, 0x66, 0xE9]); // "café" in Latin-1

        var result = await Editor.ReadAsync("f.txt", ct: Ct);

        Assert.Equal(EditStatus.Unsupported, result.Status);
        Assert.Contains("not valid UTF-8", result.Message);
    }

    [Fact]
    public async Task Missing_IsNotFound()
    {
        var result = await Editor.ReadAsync("nope.txt", ct: Ct);

        Assert.Equal(EditStatus.NotFound, result.Status);
        Assert.Null(result.Hash);
    }

    [Fact]
    public async Task MissingDirectory_IsNotFound()
    {
        var result = await Editor.ReadAsync("no/such/dir/f.txt", ct: Ct);

        Assert.Equal(EditStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task Directory_IsInvalidEdit()
    {
        Directory.CreateDirectory(Dir.Path("sub"));

        var result = await Editor.ReadAsync("sub", ct: Ct);

        Assert.Equal(EditStatus.InvalidEdit, result.Status);
    }

    [Fact]
    public async Task OverSizeLimit_IsTooLarge_EvenForASmallRange()
    {
        using var dir = new TempDirectory(maxFileBytes: 10);
        dir.WriteText("f.txt", "0123456789\n");

        var result = await dir.Editor.ReadAsync("f.txt", 1, 1, Ct);

        Assert.Equal(EditStatus.TooLarge, result.Status);
    }

    [Fact]
    public async Task AtSizeLimit_IsAllowed()
    {
        using var dir = new TempDirectory(maxFileBytes: 10);
        dir.WriteText("f.txt", "012345678\n");

        var result = await dir.Editor.ReadAsync("f.txt", ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
    }

    [Fact]
    public async Task FileRewrittenInPlaceByAnotherWriter_IsReportedAsAStatus_NeverAnException()
    {
        // Another program rewriting the file in place (truncate, then write) can shrink or grow it under a read.
        // The read must turn that into a status (IoError "changed while it was being read") rather than let an
        // exception such as EndOfStreamException escape. Timing decides which reads hit it, so this is a stress
        // test: it asserts every outcome is a status, not that the race was hit on a given run.
        string full = Dir.Path("f.txt");
        Dir.WriteText("f.txt", "start\n");
        using var stop = new CancellationTokenSource();
        var writer = Task.Run(async () =>
        {
            var random = new Random(42);
            while (!stop.IsCancellationRequested)
            {
                try { File.WriteAllText(full, new string('x', random.Next(1, 200_000))); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the reader holds it
                await Task.Yield();
            }
        }, Ct);

        HashSet<EditStatus> seen = [];
        for (int i = 0; i < 300; i++)
            seen.Add((await Editor.ReadAsync("f.txt", ct: Ct)).Status);
        await stop.CancelAsync();
        await writer;

        Assert.Subset(new HashSet<EditStatus> { EditStatus.Success, EditStatus.IoError }, seen);
    }
}
