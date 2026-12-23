using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeepSigma.FileEdit.Test;

public sealed class EditLinesTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private static CancellationToken Ct => TempDirectory.Ct;

    public void Dispose() => _dir.Dispose();

    private static string Numbered(int count, string newline = "\n") =>
        string.Concat(Enumerable.Range(1, count).Select(i => $"{i}{newline}"));

    private async Task<EditResult> Edit(string file, params LineEdit[] edits)
    {
        _dir.WriteText("f.txt", file);
        return await _dir.Editor.EditLinesAsync("f.txt", edits, ct: Ct);
    }

    private async Task AssertEdits(string file, string expected, params LineEdit[] edits)
    {
        var result = await Edit(file, edits);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(expected, _dir.ReadText("f.txt"));
        Assert.Equal(TempDirectory.Sha256(_dir.ReadBytes("f.txt")), result.Hash);
        _dir.AssertNoTempFiles();
    }

    private async Task AssertRejected(EditStatus status, string file, string messagePart, params LineEdit?[] edits)
    {
        _dir.WriteText("f.txt", file);
        byte[] before = _dir.ReadBytes("f.txt");

        var result = await _dir.Editor.EditLinesAsync("f.txt", edits!, ct: Ct);

        Assert.Equal(status, result.Status);
        Assert.Contains(messagePart, result.Message);
        _dir.AssertUnchanged("f.txt", before);
    }

    // ---- Basic operations ----

    [Fact]
    public Task ReplaceOneLine() => AssertEdits("a\nb\nc\n", "a\nB\nc\n", LineEdit.Replace(2, 2, "B"));

    [Fact]
    public Task ReplaceRange_WithMoreLines() => AssertEdits("a\nb\nc\nd\n", "a\nx\ny\nz\nd\n", LineEdit.Replace(2, 3, "x\ny\nz"));

    [Fact]
    public Task ReplaceRange_WithFewerLines() => AssertEdits("a\nb\nc\nd\n", "a\nx\nd\n", LineEdit.Replace(2, 3, "x\n"));

    [Fact]
    public Task InsertAtStart() => AssertEdits("a\nb\n", "new\na\nb\n", LineEdit.Insert(1, "new"));

    [Fact]
    public Task InsertInMiddle() => AssertEdits("a\nb\n", "a\nx\ny\nb\n", LineEdit.Insert(2, "x\ny\n"));

    [Fact]
    public Task InsertPastLastLine_Appends() => AssertEdits("a\nb\n", "a\nb\nc\n", LineEdit.Insert(3, "c"));

    [Fact]
    public Task DeleteOneLine() => AssertEdits("a\nb\nc\n", "a\nc\n", LineEdit.Delete(2, 2));

    [Fact]
    public Task DeleteRange() => AssertEdits("a\nb\nc\nd\n", "a\nd\n", LineEdit.Delete(2, 3));

    [Fact]
    public Task DeleteEverything() => AssertEdits("a\nb\n", "", LineEdit.Delete(1, 2));

    [Fact]
    public Task EndLineDefaultsToStartLine() =>
        AssertEdits("a\nb\nc\n", "a\nB\nc\n", new LineEdit(LineEditKind.Replace, 2, Text: "B"));

    // ---- Batches ----

    [Fact]
    public Task BatchNumbers_AllReferToTheOriginalFile() =>
        AssertEdits(Numbered(10), "1\nA\n2\n3\n4\n6\n7\nEIGHT\n9\n10\nZ\n",
            LineEdit.Replace(8, 8, "EIGHT"),
            LineEdit.Insert(2, "A"),
            LineEdit.Delete(5, 5),
            LineEdit.Insert(11, "Z"));

    [Fact]
    public Task InsertBeforeAReplacedRange_GoesFirst() =>
        AssertEdits("a\nb\nc\n", "a\nnew\nB\nc\n", LineEdit.Replace(2, 2, "B"), LineEdit.Insert(2, "new"));

    [Fact]
    public Task InsertJustAfterAReplacedRange() =>
        AssertEdits("a\nb\nc\n", "a\nB\nnew\nc\n", LineEdit.Insert(3, "new"), LineEdit.Replace(2, 2, "B"));

    [Fact]
    public Task InsertsAtTheSameLine_KeepBatchOrder() =>
        AssertEdits("a\nb\n", "a\n1\n2\n3\nb\n", LineEdit.Insert(2, "1"), LineEdit.Insert(2, "2"), LineEdit.Insert(2, "3"));

    [Fact]
    public Task AdjacentRanges_AreAllowed() =>
        AssertEdits(Numbered(6), "1\nX\n6\n", LineEdit.Delete(2, 3), LineEdit.Replace(4, 4, "X"), LineEdit.Delete(5, 5));

    // ---- Text handling ----

    [Theory]
    [InlineData("x", "a\nx\nc\n")]
    [InlineData("x\n", "a\nx\nc\n")]
    [InlineData("x\r\n", "a\nx\nc\n")]
    [InlineData("", "a\n\nc\n")]
    [InlineData("\n", "a\n\nc\n")]
    [InlineData("x\n\n", "a\nx\n\nc\n")]
    public Task Text_IsWholeLines_WithOneOptionalTrailingNewline(string text, string expected) =>
        AssertEdits("a\nb\nc\n", expected, LineEdit.Replace(2, 2, text));

    // ---- Line endings ----

    [Fact]
    public Task CrlfFile_NewLinesUseCrlf() =>
        AssertEdits("a\r\nb\r\nc\r\n", "a\r\nx\r\ny\r\nc\r\nz\r\n", LineEdit.Replace(2, 2, "x\ny"), LineEdit.Insert(4, "z\n"));

    [Fact]
    public Task LfFile_CrlfTextBecomesLf() =>
        AssertEdits("a\nb\n", "a\nx\ny\n", LineEdit.Replace(2, 2, "x\r\ny\r\n"));

    [Fact]
    public Task CrFile_NewLinesUseCr() =>
        AssertEdits("a\rb\rc\r", "a\rx\ry\rc\r", LineEdit.Replace(2, 2, "x\ny"));

    [Fact]
    public Task MixedFile_UntouchedLinesKeepTheirEndings_AndTheLastReplacedLineKeepsItsEnding()
    {
        // CRLF is most common. Line 3 ends with LF: its replacement's last line keeps LF, new lines get CRLF.
        return AssertEdits("1\r\n2\n3\n4\r\n5\r\n6\r\n", "1\r\n2\nx\r\ny\n4\r\n5\r\n6\r\n", LineEdit.Replace(3, 3, "x\ny"));
    }

    // ---- Final newline ----

    [Fact]
    public Task NoFinalNewline_ReplaceLastLine_StaysWithout() =>
        AssertEdits("a\nb\nc", "a\nb\nC", LineEdit.Replace(3, 3, "C\n"));

    [Fact]
    public Task NoFinalNewline_ReplaceLastLineWithSeveral_StaysWithout() =>
        AssertEdits("a\nb", "a\nx\ny", LineEdit.Replace(2, 2, "x\ny\n"));

    [Fact]
    public Task NoFinalNewline_DeleteLastLine_StaysWithout() =>
        AssertEdits("a\nb\nc", "a\nb", LineEdit.Delete(3, 3));

    [Fact]
    public Task NoFinalNewline_DeleteAdjacentLinesThroughTheEnd() =>
        AssertEdits("a\nb\nc", "a", LineEdit.Delete(2, 2), LineEdit.Delete(3, 3));

    [Fact]
    public Task NoFinalNewline_Append_StaysWithout() =>
        AssertEdits("a\nb", "a\nb\nc\nd", LineEdit.Insert(3, "c\nd\n"));

    [Fact]
    public Task NoFinalNewline_InsertBeforeAndDeleteTheLastLine() =>
        AssertEdits("a\nb\nc", "a\nb\nx", LineEdit.Insert(3, "x"), LineEdit.Delete(3, 3));

    [Fact]
    public Task NoFinalNewline_DeleteLastLineAndAppend() =>
        AssertEdits("a\nb\nc", "a\nb\nx", LineEdit.Delete(3, 3), LineEdit.Insert(4, "x"));

    [Fact]
    public Task NoFinalNewline_DeleteEverything() =>
        AssertEdits("a\nb", "", LineEdit.Delete(1, 2));

    [Fact]
    public Task FinalNewline_DeleteLastLine_KeepsIt() =>
        AssertEdits("a\nb\nc\n", "a\nb\n", LineEdit.Delete(3, 3));

    [Fact]
    public Task EmptyFile_InsertAtLineOne() =>
        AssertEdits("", "x\ny\n", LineEdit.Insert(1, "x\ny"));

    [Fact]
    public Task SingleLineWithoutNewline_InsertBefore() =>
        AssertEdits("only", "new\nonly", LineEdit.Insert(1, "new"));

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    public async Task EncodingAndBom_ArePreserved(string encodingName)
    {
        var encoding = Encoding.GetEncoding(encodingName);
        _dir.WriteBytes("f.txt", [.. encoding.GetPreamble(), .. encoding.GetBytes("ä\r\nö\r\n")]);

        await _dir.Editor.EditLinesAsync("f.txt", [LineEdit.Replace(2, 2, "ü")], ct: Ct);

        Assert.Equal([.. encoding.GetPreamble(), .. encoding.GetBytes("ä\r\nü\r\n")], _dir.ReadBytes("f.txt"));
    }

    // ---- Expected text ----

    [Fact]
    public Task ExpectedText_Matching_IsApplied() =>
        AssertEdits("a\nb\nc\n", "a\nX\n", LineEdit.Replace(2, 3, "X", expectedText: "b\nc\n"));

    [Fact]
    public Task ExpectedText_IgnoresLineEndingsAndTheTrailingNewline() =>
        AssertEdits("a\r\nb\r\nc\r\n", "a\r\n", LineEdit.Delete(2, 3, expectedText: "b\nc"));

    [Fact]
    public Task ExpectedText_Mismatch_IsNoMatch_ShowsActualText_AndAppliesNothing() =>
        AssertRejected(EditStatus.NoMatch, "a\nb\nc\n", "It currently reads:\nb",
            LineEdit.Insert(1, "valid edit that must not be applied"),
            LineEdit.Replace(2, 2, "B", expectedText: "something else"));

    [Fact]
    public Task ExpectedText_IsWhitespaceSensitive() =>
        AssertRejected(EditStatus.NoMatch, "    a\n", "edits[0]", LineEdit.Delete(1, 1, expectedText: "\ta"));

    // ---- Validation (file must be unchanged) ----

    [Fact]
    public Task EmptyBatch_IsInvalid() => AssertRejected(EditStatus.InvalidEdit, "a\n", "no edits");

    [Fact]
    public Task NullEdit_IsInvalid() => AssertRejected(EditStatus.InvalidEdit, "a\n", "edits[1] is null", LineEdit.Delete(1, 1), null);

    [Fact]
    public Task UnknownKind_IsInvalid() =>
        AssertRejected(EditStatus.InvalidEdit, "a\n", "unknown kind", new LineEdit((LineEditKind)99, 1, Text: "x"));

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public Task Insert_OutOfRange_IsInvalid(int line) =>
        AssertRejected(EditStatus.InvalidEdit, "a\nb\nc\n", "startLine must be 1 to 4", LineEdit.Insert(line, "x"));

    [Fact]
    public Task Insert_WithoutText_IsInvalid() =>
        AssertRejected(EditStatus.InvalidEdit, "a\n", "Insert needs text", new LineEdit(LineEditKind.Insert, 1));

    [Fact]
    public Task Insert_WithEndLine_IsInvalid() =>
        AssertRejected(EditStatus.InvalidEdit, "a\nb\n", "not endLine", new LineEdit(LineEditKind.Insert, 1, 2, "x"));

    [Fact]
    public Task Insert_WithExpectedText_IsInvalid() =>
        AssertRejected(EditStatus.InvalidEdit, "a\n", "does not apply to Insert", new LineEdit(LineEditKind.Insert, 1, Text: "x", ExpectedText: "a"));

    [Fact]
    public Task Replace_WithoutText_IsInvalid() =>
        AssertRejected(EditStatus.InvalidEdit, "a\n", "Replace needs text", new LineEdit(LineEditKind.Replace, 1));

    [Fact]
    public Task Delete_WithText_IsInvalid() =>
        AssertRejected(EditStatus.InvalidEdit, "a\n", "Delete takes no text", new LineEdit(LineEditKind.Delete, 1, Text: "x"));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 4)]
    [InlineData(4, 4)]
    public Task Range_Invalid(int start, int end) =>
        AssertRejected(EditStatus.InvalidEdit, "a\nb\nc\n", "not a valid range", LineEdit.Delete(start, end));

    [Fact]
    public Task AnyEditOnAnEmptyFileButInsert_IsInvalid() =>
        AssertRejected(EditStatus.InvalidEdit, "", "0 lines", LineEdit.Delete(1, 1));

    [Fact]
    public Task OverlappingRanges_AreInvalid_AndNamed() =>
        AssertRejected(EditStatus.InvalidEdit, Numbered(6), "edits[1] (lines 2-4) and edits[0] (lines 4-5) overlap",
            LineEdit.Delete(4, 5), LineEdit.Replace(2, 4, "x"));

    [Fact]
    public Task InsertInsideARange_IsInvalid() =>
        AssertRejected(EditStatus.InvalidEdit, Numbered(6), "inside edits[0]",
            LineEdit.Replace(2, 4, "x"), LineEdit.Insert(3, "y"));

    [Fact]
    public Task NulInText_IsInvalid() =>
        AssertRejected(EditStatus.InvalidEdit, "a\n", "NUL", LineEdit.Replace(1, 1, "\0"));

    [Fact]
    public async Task Missing_IsNotFound()
    {
        var result = await _dir.Editor.EditLinesAsync("nope.txt", [LineEdit.Insert(1, "x")], ct: Ct);

        Assert.Equal(EditStatus.NotFound, result.Status);
    }

    // ---- Options ----

    [Fact]
    public async Task DryRun_ReturnsTheDiff_AndWritesNothing()
    {
        _dir.WriteText("f.txt", Numbered(10));
        byte[] before = _dir.ReadBytes("f.txt");

        var result = await _dir.Editor.EditLinesAsync("f.txt",
            [LineEdit.Insert(1, "top"), LineEdit.Replace(9, 9, "nine")], new() { DryRun = true }, Ct);

        Assert.Equal("""
            --- a/f.txt
            +++ b/f.txt
            @@ -1,3 +1,4 @@
            +top
             1
             2
             3
            @@ -6,5 +7,5 @@
             6
             7
             8
            -9
            +nine
             10

            """.ReplaceLineEndings("\n"), result.Diff);
        _dir.AssertUnchanged("f.txt", before);
    }

    [Fact]
    public async Task ExpectedHash_Mismatch_IsStale_AndUnchanged()
    {
        _dir.WriteText("f.txt", "a\n");
        byte[] before = _dir.ReadBytes("f.txt");

        var result = await _dir.Editor.EditLinesAsync("f.txt", [LineEdit.Delete(1, 1)], new() { ExpectedHash = "0000" }, Ct);

        Assert.Equal(EditStatus.Stale, result.Status);
        _dir.AssertUnchanged("f.txt", before);
    }

    [Fact]
    public async Task Message_SummarizesTheBatch()
    {
        var result = await Edit("a\nb\nc\n", LineEdit.Replace(1, 2, "x"), LineEdit.Insert(4, "y\nz"));

        Assert.Equal("Applied 2 line edits to 'f.txt' (+3 -2 lines; 3 -> 4).", result.Message);
    }

    // ---- Concurrency ----

    [Fact]
    public async Task ParallelBatchesOnOneFile_NoUpdateIsLost()
    {
        _dir.WriteText("f.txt", "END\n");

        var results = await Task.WhenAll(Enumerable.Range(0, 25).Select(i =>
            Task.Run(() => _dir.Editor.EditLinesAsync("f.txt", [LineEdit.Insert(1, $"line {i}")], ct: Ct), Ct)));

        Assert.All(results, r => Assert.Equal(EditStatus.Success, r.Status));
        string text = _dir.ReadText("f.txt");
        Assert.All(Enumerable.Range(0, 25), i => Assert.Contains($"line {i}\n", text));
        Assert.EndsWith("END\n", text);
    }

    [Fact]
    public async Task ParallelBatchesOnDifferentFiles_AllLand()
    {
        string[] names = [.. Enumerable.Range(0, 20).Select(i => $"f{i}.txt")];
        foreach (var n in names)
            _dir.WriteText(n, "a\nb\n");

        var results = await Task.WhenAll(names.Select(n =>
            Task.Run(() => _dir.Editor.EditLinesAsync(n, [LineEdit.Replace(2, 2, n)], ct: Ct), Ct)));

        Assert.All(results, r => Assert.Equal(EditStatus.Success, r.Status));
        Assert.All(names, n => Assert.Equal($"a\n{n}\n", _dir.ReadText(n)));
    }

    // ---- JSON from an agent's tool call ----

    [Fact]
    public async Task EditsDeserializedFromJson_Apply()
    {
        const string json = """
            [
              { "kind": "replace", "startLine": 2, "endLine": 3, "text": "B\nC", "expectedText": "b\nc" },
              { "kind": "insert", "startLine": 1, "text": "header" },
              { "kind": "delete", "startLine": 4 }
            ]
            """;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
        var edits = JsonSerializer.Deserialize<List<LineEdit>>(json, options)!;
        _dir.WriteText("f.txt", "a\nb\nc\nd\ne\n");

        var result = await _dir.Editor.EditLinesAsync("f.txt", edits, ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal("header\na\nB\nC\ne\n", _dir.ReadText("f.txt"));
    }
}
