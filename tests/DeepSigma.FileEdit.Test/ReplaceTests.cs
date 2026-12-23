using System.Text;

namespace DeepSigma.FileEdit.Test;

public sealed class ReplaceTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private static CancellationToken Ct => TempDirectory.Ct;

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task UniqueMatch_IsReplaced_AndReportsItsLine()
    {
        _dir.WriteText("f.cs", "class A\n{\n    int x = 1;\n}\n");

        var result = await _dir.Editor.ReplaceAsync("f.cs", "int x = 1;", "int x = 2;", ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Contains("line 3", result.Message);
        Assert.Equal("class A\n{\n    int x = 2;\n}\n", _dir.ReadText("f.cs"));
        Assert.Equal(TempDirectory.Sha256(_dir.ReadBytes("f.cs")), result.Hash);
        Assert.Null(result.Diff); // not requested
        _dir.AssertNoTempFiles();
    }

    [Theory]
    [InlineData("    foo", "\tfoo\n")]   // indentation differs
    [InlineData("foo ", "foo\n")]        // trailing space
    [InlineData("Foo", "foo\n")]         // case
    [InlineData("foo\n\nbar", "foo\nbar\n")] // blank line
    public async Task Whitespace_AndCase_MustMatchExactly(string oldText, string file)
    {
        _dir.WriteText("f.txt", file);
        byte[] before = _dir.ReadBytes("f.txt");

        var result = await _dir.Editor.ReplaceAsync("f.txt", oldText, "x", ct: Ct);

        Assert.Equal(EditStatus.NoMatch, result.Status);
        _dir.AssertUnchanged("f.txt", before);
    }

    [Fact]
    public async Task LfSearch_MatchesCrlfFile_AndReplacementUsesCrlf()
    {
        _dir.WriteText("f.txt", "one\r\ntwo\r\nthree\r\n");

        var result = await _dir.Editor.ReplaceAsync("f.txt", "one\ntwo\n", "1\n2\n2.5\n", ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal("1\r\n2\r\n2.5\r\nthree\r\n", _dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task CrlfSearch_MatchesLfFile()
    {
        _dir.WriteText("f.txt", "one\ntwo\nthree\n");

        await _dir.Editor.ReplaceAsync("f.txt", "two\r\nthree", "TWO\r\nTHREE", ct: Ct);

        Assert.Equal("one\nTWO\nTHREE\n", _dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task CrOnlyFile_IsMatched_AndKeepsCr()
    {
        _dir.WriteText("f.txt", "a\rb\rc\r");

        await _dir.Editor.ReplaceAsync("f.txt", "b\nc", "B\nC", ct: Ct);

        Assert.Equal("a\rB\rC\r", _dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task MixedEndings_UntouchedLinesKeepTheirEndings()
    {
        // 3 CRLF, 1 LF: the replacement uses CRLF; the LF line outside the match is left alone.
        _dir.WriteText("f.txt", "a\r\nb\nc\r\nd\r\ne\r\n");

        await _dir.Editor.ReplaceAsync("f.txt", "c\nd\n", "C\nD\n", ct: Ct);

        Assert.Equal("a\r\nb\nC\r\nD\r\ne\r\n", _dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task MatchSpanningMixedEndings_IsFound()
    {
        _dir.WriteText("f.txt", "a\r\nb\nc\r\n");

        var result = await _dir.Editor.ReplaceAsync("f.txt", "a\nb\nc", "x", ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal("x\r\n", _dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task MultipleMatches_AreAmbiguous_WithCountAndLines_AndUnchanged()
    {
        _dir.WriteText("f.txt", "x\nfoo\nx\nx\nfoo\nx\nfoo\n");
        byte[] before = _dir.ReadBytes("f.txt");

        var result = await _dir.Editor.ReplaceAsync("f.txt", "foo", "bar", ct: Ct);

        Assert.Equal(EditStatus.Ambiguous, result.Status);
        Assert.Contains("3 times", result.Message);
        Assert.Contains("lines 2, 5, 7", result.Message);
        _dir.AssertUnchanged("f.txt", before);
    }

    [Fact]
    public async Task AmbiguousLineList_IsCapped()
    {
        _dir.WriteText("f.txt", string.Concat(Enumerable.Repeat("dup\n", 25)));

        var result = await _dir.Editor.ReplaceAsync("f.txt", "dup", "x", ct: Ct);

        Assert.Contains("25 times", result.Message);
        Assert.Contains("and 5 more", result.Message);
    }

    [Fact]
    public async Task ReplaceAll_ReplacesEveryMatch_AndListsLines()
    {
        _dir.WriteText("f.txt", "foo\nx\nfoo\nfoo bar foo\n");

        var result = await _dir.Editor.ReplaceAsync("f.txt", "foo", "baz", replaceAll: true, ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Contains("4 occurrences", result.Message);
        Assert.Contains("lines 1, 3, 4, 4", result.Message);
        Assert.Equal("baz\nx\nbaz\nbaz bar baz\n", _dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task ReplaceAll_WithNoMatch_IsNoMatch()
    {
        _dir.WriteText("f.txt", "a\n");

        var result = await _dir.Editor.ReplaceAsync("f.txt", "zzz", "y", replaceAll: true, ct: Ct);

        Assert.Equal(EditStatus.NoMatch, result.Status);
    }

    [Fact]
    public async Task OverlappingOccurrences_AreCountedWithoutOverlap()
    {
        _dir.WriteText("f.txt", "aaaa");

        var ambiguous = await _dir.Editor.ReplaceAsync("f.txt", "aa", "b", ct: Ct);
        var all = await _dir.Editor.ReplaceAsync("f.txt", "aa", "b", replaceAll: true, ct: Ct);

        Assert.Contains("2 times", ambiguous.Message);
        Assert.Equal(EditStatus.Success, all.Status);
        Assert.Equal("bb", _dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task EmptyNewText_DeletesTheMatch()
    {
        _dir.WriteText("f.txt", "keep\ndrop me\nkeep\n");

        await _dir.Editor.ReplaceAsync("f.txt", "drop me\n", "", ct: Ct);

        Assert.Equal("keep\nkeep\n", _dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task EmptyOldText_IsInvalidEdit_AndUnchanged()
    {
        _dir.WriteText("f.txt", "a\n");
        byte[] before = _dir.ReadBytes("f.txt");

        var result = await _dir.Editor.ReplaceAsync("f.txt", "", "x", ct: Ct);

        Assert.Equal(EditStatus.InvalidEdit, result.Status);
        _dir.AssertUnchanged("f.txt", before);
    }

    [Fact]
    public async Task NulInNewText_IsInvalidEdit_AndUnchanged()
    {
        _dir.WriteText("f.txt", "a\n");
        byte[] before = _dir.ReadBytes("f.txt");

        var result = await _dir.Editor.ReplaceAsync("f.txt", "a", "\0", ct: Ct);

        Assert.Equal(EditStatus.InvalidEdit, result.Status);
        _dir.AssertUnchanged("f.txt", before);
    }

    [Fact]
    public async Task SameText_IsSuccess_WithoutWriting()
    {
        _dir.WriteText("f.txt", "a\n");
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(_dir.Path("f.txt"), stamp);

        var result = await _dir.Editor.ReplaceAsync("f.txt", "a", "a", ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Contains("No changes", result.Message);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(_dir.Path("f.txt")));
    }

    [Fact]
    public async Task LastLineWithoutNewline_StaysWithoutNewline()
    {
        _dir.WriteText("f.txt", "a\nlast");

        await _dir.Editor.ReplaceAsync("f.txt", "last", "LAST", ct: Ct);

        Assert.Equal("a\nLAST", _dir.ReadText("f.txt"));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-32BE")]
    public async Task EncodingAndBom_ArePreserved(string encodingName)
    {
        var encoding = Encoding.GetEncoding(encodingName);
        _dir.WriteBytes("f.txt", [.. encoding.GetPreamble(), .. encoding.GetBytes("héllo 😀\r\nwörld\r\n")]);

        await _dir.Editor.ReplaceAsync("f.txt", "😀\nwörld", "🎉\nworld", ct: Ct);

        Assert.Equal([.. encoding.GetPreamble(), .. encoding.GetBytes("héllo 🎉\r\nworld\r\n")], _dir.ReadBytes("f.txt"));
    }

    [Fact]
    public async Task ResultOverSizeLimit_IsTooLarge_AndUnchanged()
    {
        using var dir = new TempDirectory(maxFileBytes: 10);
        dir.WriteText("f.txt", "abc\n");
        byte[] before = dir.ReadBytes("f.txt");

        var result = await dir.Editor.ReplaceAsync("f.txt", "abc", "abcdefghijk", ct: Ct);

        Assert.Equal(EditStatus.TooLarge, result.Status);
        dir.AssertUnchanged("f.txt", before);
    }

    [Fact]
    public async Task Missing_IsNotFound()
    {
        var result = await _dir.Editor.ReplaceAsync("nope.txt", "a", "b", ct: Ct);

        Assert.Equal(EditStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task Binary_IsUnsupported_AndUnchanged()
    {
        byte[] before = [0x61, 0x00, 0x62];
        _dir.WriteBytes("f.bin", before);

        var result = await _dir.Editor.ReplaceAsync("f.bin", "a", "b", ct: Ct);

        Assert.Equal(EditStatus.Unsupported, result.Status);
        _dir.AssertUnchanged("f.bin", before);
    }

    [Fact]
    public async Task ParallelReplacesOfOneFile_NoUpdateIsLost()
    {
        // Each edit must see every earlier edit; without per-path locking some appended lines would be lost.
        _dir.WriteText("f.txt", "START\nEND\n");

        var results = await Task.WhenAll(Enumerable.Range(0, 30).Select(i =>
            Task.Run(() => _dir.Editor.ReplaceAsync("f.txt", "END", $"line {i}\nEND", ct: Ct), Ct)));

        Assert.All(results, r => Assert.Equal(EditStatus.Success, r.Status));
        string text = _dir.ReadText("f.txt");
        Assert.All(Enumerable.Range(0, 30), i => Assert.Contains($"line {i}\n", text));
        Assert.Equal(32, text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        _dir.AssertNoTempFiles();
    }

    [Fact]
    public async Task ParallelReplacesOfDifferentFiles_AllLand()
    {
        string[] names = [.. Enumerable.Range(0, 20).Select(i => $"f{i}.txt")];
        foreach (var n in names)
            _dir.WriteText(n, "value = old\n");

        var results = await Task.WhenAll(names.Select(n =>
            Task.Run(() => _dir.Editor.ReplaceAsync(n, "old", n, ct: Ct), Ct)));

        Assert.All(results, r => Assert.Equal(EditStatus.Success, r.Status));
        Assert.All(names, n => Assert.Equal($"value = {n}\n", _dir.ReadText(n)));
    }
}
