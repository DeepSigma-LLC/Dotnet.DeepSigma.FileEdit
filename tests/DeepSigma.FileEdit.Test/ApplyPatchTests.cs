using System.Text;

namespace DeepSigma.FileEdit.Test;

public sealed class ApplyPatchTests : FileEditTestBase
{
    private Task<EditResult> Apply(string patch, EditOptions? options = null) =>
        Editor.ApplyPatchAsync(Lf(patch), options, Ct);

    private Task AssertRejected(string patch, EditStatus status, string messagePart) =>
        AssertNothingChanges(() => Editor.ApplyPatchAsync(patch, ct: Ct), status, messagePart);

    // ---- Modify ----

    [Fact]
    public async Task GitStylePatch_ModifiesTheFile()
    {
        Dir.WriteText("src/a.txt", "one\ntwo\nthree\n");

        var result = await Apply("""
            diff --git a/src/a.txt b/src/a.txt
            index 1111111..2222222 100644
            --- a/src/a.txt
            +++ b/src/a.txt
            @@ -1,3 +1,3 @@
             one
            -two
            +TWO
             three
            """);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal("one\nTWO\nthree\n", Dir.ReadText("src/a.txt"));
        var file = Assert.Single(result.Files);
        Assert.Equal(("src/a.txt", EditStatus.Success), (file.Path, file.Status));
        Assert.Equal(TempDirectory.Sha256(Dir.ReadBytes("src/a.txt")), file.Hash);
        Assert.Null(result.Diff);
        Dir.AssertNoTempFiles();
    }

    [Fact]
    public async Task PlainDiffU_WithTimestampsAndNoPrefixes()
    {
        Dir.WriteText("a.txt", "x\ny\n");

        var result = await Apply("""
            --- a.txt	2024-01-01 10:00:00.000000000 +0000
            +++ a.txt	2024-01-02 10:00:00.000000000 +0000
            @@ -1,2 +1,2 @@
            -x
            +X
             y
            """);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal("X\ny\n", Dir.ReadText("a.txt"));
    }

    [Fact]
    public async Task MultipleHunks_LaterHeadersCountEarlierChanges()
    {
        Dir.WriteText("f.txt", Numbered(20));

        var result = await Apply("""
            --- a/f.txt
            +++ b/f.txt
            @@ -2,3 +2,4 @@
             2
            +2.5
             3
             4
            @@ -15,3 +16,2 @@
             15
            -16
             17
            """);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal(Numbered(20).Replace("2\n3\n", "2\n2.5\n3\n").Replace("16\n", ""), Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task PureInsertionHunk_WithoutContext()
    {
        Dir.WriteText("f.txt", "a\nb\nc\n");

        await Apply("--- a/f.txt\n+++ b/f.txt\n@@ -2,0 +3,2 @@\n+x\n+y\n");

        Assert.Equal("a\nb\nx\ny\nc\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task InsertionAtTheTop()
    {
        Dir.WriteText("f.txt", "a\n");

        await Apply("--- a/f.txt\n+++ b/f.txt\n@@ -0,0 +1 @@\n+top\n");

        Assert.Equal("top\na\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task BlankContextLineWithoutItsSpace_IsAccepted()
    {
        Dir.WriteText("f.txt", "a\n\nb\n");

        var result = await Apply("--- a/f.txt\n+++ b/f.txt\n@@ -1,3 +1,3 @@\n a\n\n-b\n+B\n");

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal("a\n\nB\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task CrlfFile_PatchedWithLfPatch_KeepsCrlf()
    {
        Dir.WriteText("f.txt", "a\r\nb\r\nc\r\n");

        await Apply("--- a/f.txt\n+++ b/f.txt\n@@ -1,3 +1,4 @@\n a\n-b\n+B\n+B2\n c\n");

        Assert.Equal("a\r\nB\r\nB2\r\nc\r\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task MixedEndings_ContextLinesAreNotRewritten()
    {
        // Line 2 ends with LF in a mostly-CRLF file; as context between two changes it must keep its LF.
        Dir.WriteText("f.txt", "1\r\n2\n3\r\n4\r\n");

        await Apply("--- a/f.txt\n+++ b/f.txt\n@@ -1,3 +1,3 @@\n-1\n+one\n 2\n-3\n+three\n");

        Assert.Equal("one\r\n2\nthree\r\n4\r\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task PatchWithCrlfLineEndings_IsAccepted()
    {
        Dir.WriteText("f.txt", "a\nb\n");

        var result = await Editor.ApplyPatchAsync("--- a/f.txt\r\n+++ b/f.txt\r\n@@ -1,2 +1,2 @@\r\n a\r\n-b\r\n+B\r\n", ct: Ct);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal("a\nB\n", Dir.ReadText("f.txt"));
    }

    [Theory]
    [InlineData("utf-16")]
    [InlineData("utf-8")]
    public async Task EncodingAndBom_ArePreserved(string encodingName)
    {
        var encoding = Encoding.GetEncoding(encodingName);
        Dir.WriteBytes("f.txt", [.. encoding.GetPreamble(), .. encoding.GetBytes("ä\nö\n")]);

        await Apply("--- a/f.txt\n+++ b/f.txt\n@@ -1,2 +1,2 @@\n ä\n-ö\n+ü\n");

        Assert.Equal([.. encoding.GetPreamble(), .. encoding.GetBytes("ä\nü\n")], Dir.ReadBytes("f.txt"));
    }

    // ---- Offsets ----

    [Fact]
    public async Task ShiftedFile_UniqueContext_AppliesAtAnOffset()
    {
        Dir.WriteText("f.txt", "new1\nnew2\nnew3\n" + Numbered(10));

        var result = await Apply("--- a/f.txt\n+++ b/f.txt\n@@ -4,3 +4,3 @@\n 4\n-5\n+five\n 6\n");

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Contains("hunk 1 at offset +3", result.Files[0].Message);
        Assert.Contains("4\nfive\n6\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task ShiftedFile_ContextFoundTwice_IsAmbiguous_AndUnchanged()
    {
        Dir.WriteText("f.txt", "x\na\nb\nx\na\nb\n");

        await AssertRejected("--- a/f.txt\n+++ b/f.txt\n@@ -9,2 +9,2 @@\n a\n-b\n+B\n", EditStatus.Ambiguous, "lines 2, 5");
    }

    [Fact]
    public async Task ContextAtTheStatedLine_WinsEvenIfItAlsoAppearsElsewhere()
    {
        Dir.WriteText("f.txt", "a\nb\na\nb\n");

        await Apply("--- a/f.txt\n+++ b/f.txt\n@@ -3,2 +3,2 @@\n a\n-b\n+B\n");

        Assert.Equal("a\nb\na\nB\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task ContextMismatch_IsNoMatch_ShowsWhatWasExpected_AndUnchanged()
    {
        Dir.WriteText("f.txt", "a\nb\nc\n");

        await AssertRejected(Lf("--- a/f.txt\n+++ b/f.txt\n@@ -1,3 +1,3 @@\n a\n-B\n+x\n c\n"), EditStatus.NoMatch, "It expects, at line 1:\na\nB\nc");
    }

    [Fact]
    public async Task WhitespaceInContext_MustMatchExactly()
    {
        Dir.WriteText("f.txt", "\tindented\nb\n");

        await AssertRejected("--- a/f.txt\n+++ b/f.txt\n@@ -1,2 +1,2 @@\n     indented\n-b\n+B\n", EditStatus.NoMatch, "not found");
    }

    // ---- Final newline ----

    [Fact]
    public async Task NoFinalNewline_ChangingTheLastLine_StaysWithout()
    {
        Dir.WriteText("f.txt", "a\nb");

        await Apply("--- a/f.txt\n+++ b/f.txt\n@@ -1,2 +1,2 @@\n a\n-b\n\\ No newline at end of file\n+B\n\\ No newline at end of file\n");

        Assert.Equal("a\nB", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task Patch_CanAddAFinalNewline()
    {
        Dir.WriteText("f.txt", "a\nb");

        await Apply("--- a/f.txt\n+++ b/f.txt\n@@ -1,2 +1,2 @@\n a\n-b\n\\ No newline at end of file\n+b\n");

        Assert.Equal("a\nb\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task Patch_CanRemoveAFinalNewline()
    {
        Dir.WriteText("f.txt", "a\nb\n");

        await Apply("--- a/f.txt\n+++ b/f.txt\n@@ -1,2 +1,2 @@\n a\n-b\n+b\n\\ No newline at end of file\n");

        Assert.Equal("a\nb", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task UnmarkedPatch_KeepsTheFilesFinalNewlineState()
    {
        // Hand-written patches often omit the marker; the file's own state is kept.
        Dir.WriteText("f.txt", "a\nb");

        await Apply("--- a/f.txt\n+++ b/f.txt\n@@ -1,2 +1,2 @@\n a\n-b\n+B\n");

        Assert.Equal("a\nB", Dir.ReadText("f.txt"));
    }

    // ---- Create and delete ----

    [Fact]
    public async Task MultiFile_CreateModifyDelete()
    {
        Dir.WriteText("keep.txt", "old\n");
        Dir.WriteText("gone.txt", "bye\nnow\n");

        var result = await Apply("""
            diff --git a/new/dir/created.txt b/new/dir/created.txt
            new file mode 100644
            --- /dev/null
            +++ b/new/dir/created.txt
            @@ -0,0 +1,2 @@
            +hello
            +world
            diff --git a/keep.txt b/keep.txt
            --- a/keep.txt
            +++ b/keep.txt
            @@ -1 +1 @@
            -old
            +new
            diff --git a/gone.txt b/gone.txt
            deleted file mode 100644
            --- a/gone.txt
            +++ /dev/null
            @@ -1,2 +0,0 @@
            -bye
            -now
            """);

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal(["new/dir/created.txt", "keep.txt", "gone.txt"], result.Files.Select(f => f.Path));
        Assert.All(result.Files, f => Assert.Equal(EditStatus.Success, f.Status));
        Assert.Equal("hello\nworld\n", Dir.ReadText("new/dir/created.txt"));
        Assert.Equal("new\n", Dir.ReadText("keep.txt"));
        Assert.False(File.Exists(Dir.Path("gone.txt")));
        Assert.Null(result.Files[2].Hash);
        Assert.Equal(TempDirectory.Sha256(Dir.ReadBytes("keep.txt")), result.Files[1].Hash);
    }

    [Fact]
    public async Task Create_WithoutFinalNewline()
    {
        await Apply("--- /dev/null\n+++ b/f.txt\n@@ -0,0 +1 @@\n+only\n\\ No newline at end of file\n");

        Assert.Equal("only", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task Create_OfAnExistingFile_IsAlreadyExists_AndNothingIsWritten()
    {
        Dir.WriteText("exists.txt", "mine\n");
        Dir.WriteText("other.txt", "a\n");

        var before = Dir.Snapshot();
        var result = await Apply("""
            --- a/other.txt
            +++ b/other.txt
            @@ -1 +1 @@
            -a
            +b
            --- /dev/null
            +++ b/exists.txt
            @@ -0,0 +1 @@
            +theirs
            """);

        Assert.Equal(EditStatus.AlreadyExists, result.Status);
        Assert.Equal([EditStatus.Skipped, EditStatus.AlreadyExists], result.Files.Select(f => f.Status));
        Dir.AssertSnapshot(before);
    }

    [Fact]
    public async Task Delete_WhenContentDiffers_IsNoMatch_AndUnchanged()
    {
        Dir.WriteText("f.txt", "a\nb\nc\n");

        await AssertRejected("--- a/f.txt\n+++ /dev/null\n@@ -1,2 +0,0 @@\n-a\n-b\n", EditStatus.NoMatch, "was not deleted");
    }

    [Fact]
    public async Task Delete_OfAMissingFile_IsNotFound()
    {
        var result = await Apply("--- a/f.txt\n+++ /dev/null\n@@ -1 +0,0 @@\n-a\n");

        Assert.Equal(EditStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task OneInvalidFile_NothingIsWritten_AndValidFilesAreSkipped()
    {
        Dir.WriteText("a.txt", "a\n");
        Dir.WriteText("b.txt", "b\n");
        var before = Dir.Snapshot();

        var result = await Apply("""
            --- /dev/null
            +++ b/c.txt
            @@ -0,0 +1 @@
            +c
            --- a/a.txt
            +++ b/a.txt
            @@ -1 +1 @@
            -a
            +A
            --- a/b.txt
            +++ b/b.txt
            @@ -1 +1 @@
            -WRONG
            +B
            """);

        Assert.Equal(EditStatus.NoMatch, result.Status);
        Assert.Contains("1 of 3 files failed validation; nothing was written", result.Message);
        Assert.Equal([EditStatus.Skipped, EditStatus.Skipped, EditStatus.NoMatch], result.Files.Select(f => f.Status));
        Dir.AssertSnapshot(before);
    }

    [Fact]
    public async Task WriteFailureMidway_EarlierFilesStayWritten_LaterAreNotAttempted()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Uses the Windows read-only attribute to make one write fail.");
        Dir.WriteText("1.txt", "a\n");
        Dir.WriteText("2.txt", "a\n");
        Dir.WriteText("3.txt", "a\n");
        File.SetAttributes(Dir.Path("2.txt"), FileAttributes.ReadOnly);
        try
        {
            string patch = string.Concat(Enumerable.Range(1, 3).Select(i => $"--- a/{i}.txt\n+++ b/{i}.txt\n@@ -1 +1 @@\n-a\n+b\n"));

            var result = await Editor.ApplyPatchAsync(patch, ct: Ct);

            Assert.Equal(EditStatus.IoError, result.Status);
            Assert.Contains("partly applied", result.Message);
            Assert.Equal([EditStatus.Success, EditStatus.IoError, EditStatus.Skipped], result.Files.Select(f => f.Status));
            Assert.Equal("b\n", Dir.ReadText("1.txt"));
            Assert.Equal("a\n", Dir.ReadText("2.txt"));
            Assert.Equal("a\n", Dir.ReadText("3.txt"));
            Dir.AssertNoTempFiles();
        }
        finally
        {
            File.SetAttributes(Dir.Path("2.txt"), FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task BinaryTarget_IsUnsupported_AndUnchanged()
    {
        Dir.WriteBytes("f.bin", [0x61, 0x00, 0x0A]);

        await AssertRejected("--- a/f.bin\n+++ b/f.bin\n@@ -1 +1 @@\n-a\n+b\n", EditStatus.Unsupported, "binary");
    }

    // ---- Malformed and rejected patches (nothing may change) ----

    [Theory]
    [InlineData("", "no file changes")]
    [InlineData("just some text\n", "no file changes")]
    [InlineData("@@ -1 +1 @@\n-a\n+b\n", "line 1: a hunk without")]
    [InlineData("--- a/f.txt\n+++ b/f.txt\n@@ -1 +1\n-a\n+b\n", "line 3: malformed hunk header")]
    [InlineData("--- a/f.txt\n+++ b/f.txt\n@@ -1,3 +1,3 @@\n a\n-b\n+B\n", "ends early")]
    [InlineData("--- a/f.txt\n+++ b/f.txt\n@@ -1,2 +1,2 @@\n a\n-b\n+B\n+extra\n", "line 7: hunk '@@ -1,2 +1,2 @@' has more lines than its header says")]
    [InlineData("--- a/f.txt\n+++ b/f.txt\n@@ -1,2 +1,2 @@\n a\n?b\n", "line 5: unexpected line")]
    [InlineData("--- a/f.txt\n+++ b/f.txt\n", "has no hunks")]
    [InlineData("diff --git a/a b/b\nsimilarity index 100%\nrename from a\nrename to b\n", "renames and copies are not supported")]
    [InlineData("diff --git a/x.png b/x.png\nBinary files a/x.png and b/x.png differ\n", "binary patches are not supported")]
    [InlineData("--- a/f.txt\n+++ b/g.txt\n@@ -1 +1 @@\n-a\n+b\n", "Renames are not supported")]
    [InlineData("--- /dev/null\n+++ /dev/null\n", "/dev/null on both sides")]
    [InlineData("--- a/../outside.txt\n+++ b/../outside.txt\n@@ -1 +1 @@\n-a\n+b\n", "outside the root")]
    [InlineData("--- a/f.txt\n+++ b/f.txt\n@@ -1 +1 @@\n-a\n+b\n--- a/f.txt\n+++ b/f.txt\n@@ -1 +1 @@\n-b\n+c\n", "appears more than once")]
    [InlineData("--- /dev/null\n+++ b/n.txt\n@@ -1,1 +1,2 @@\n x\n+y\n", "creates 'n.txt' but has context")]
    public async Task MalformedOrUnsupported_IsInvalidEdit_AndChangesNothing(string patch, string messagePart)
    {
        Dir.WriteText("f.txt", "a\nb\nc\n");

        await AssertRejected(patch, EditStatus.InvalidEdit, messagePart);
    }

    [Fact]
    public async Task FormatPatchSignature_IsIgnored()
    {
        Dir.WriteText("f.txt", "a\n");

        var result = await Apply("From abc Mon Sep 17 00:00:00 2001\nSubject: [PATCH] x\n---\n f.txt | 2 +-\n\n--- a/f.txt\n+++ b/f.txt\n@@ -1 +1 @@\n-a\n+b\n-- \n2.45.0\n");

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal("b\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task GitQuotedPathWithOctalEscapes_IsUnquoted()
    {
        Dir.WriteText("café.txt", "a\n");

        var result = await Apply("--- \"a/caf\\303\\251.txt\"\n+++ \"b/caf\\303\\251.txt\"\n@@ -1 +1 @@\n-a\n+b\n");

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal("b\n", Dir.ReadText("café.txt"));
    }

    // ---- Round trips: this library's own diffs apply back ----

    [Theory]
    [InlineData("1\n2\n3\n4\n5\n6\n7\n8\n9\n10\n11\n12\n")]
    [InlineData("1\r\n2\r\n3\r\n4\r\n5\r\n6\r\n7\r\n8\r\n9\r\n10\r\n11\r\n12")]
    [InlineData("1\n2\r\n3\n4\r5\n6\n7\n8\n9\n10\n11\n12")]
    public async Task DryRunDiffOfALineEdit_AppliesBackToTheSameResult(string original)
    {
        LineEdit[] edits = [LineEdit.Insert(1, "top"), LineEdit.Replace(6, 7, "six\nseven\nmore"), LineEdit.Delete(12, 12), LineEdit.Insert(13, "tail")];

        Dir.WriteText("expected.txt", original);
        await Editor.EditLinesAsync("expected.txt", edits, ct: Ct);
        Dir.WriteText("f.txt", original);
        var preview = await Editor.EditLinesAsync("f.txt", edits, new() { DryRun = true }, Ct);

        var applied = await Editor.ApplyPatchAsync(preview.Diff!, ct: Ct);

        Assert.Equal(EditStatus.Success, applied.Status);
        Assert.Equal(Dir.ReadBytes("expected.txt"), Dir.ReadBytes("f.txt"));
    }

    [Fact]
    public async Task DryRunDiffOfACreate_AppliesBack()
    {
        var preview = await Editor.CreateAsync("dir/new.txt", "x\ny", new() { DryRun = true }, Ct);

        var applied = await Editor.ApplyPatchAsync(preview.Diff!, ct: Ct);

        Assert.Equal(EditStatus.Success, applied.Status);
        Assert.Equal("x\ny", Dir.ReadText("dir/new.txt"));
    }

    // ---- Options ----

    [Fact]
    public async Task DryRun_ReturnsCombinedDiffAndPreviews_AndWritesNothing()
    {
        Dir.WriteText("a.txt", "a\n");
        var before = Dir.Snapshot();

        var result = await Apply("--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n-a\n+A\n--- /dev/null\n+++ b/b.txt\n@@ -0,0 +1 @@\n+b\n",
            new() { DryRun = true });

        Assert.Equal(EditStatus.Success, result.Status);
        Assert.StartsWith("Dry run", result.Message);
        Assert.Equal("--- a/a.txt\n+++ b/a.txt\n@@ -1,1 +1,1 @@\n-a\n+A\n--- /dev/null\n+++ b/b.txt\n@@ -0,0 +1,1 @@\n+b\n", result.Diff);
        Assert.Equal(2, result.Files.Count);
        Assert.All(result.Files, f => Assert.StartsWith("Dry run", f.Message));
        Dir.AssertSnapshot(before);
    }

    [Fact]
    public async Task ExpectedHash_IsNotSupported()
    {
        Dir.WriteText("f.txt", "a\n");

        var result = await Apply("--- a/f.txt\n+++ b/f.txt\n@@ -1 +1 @@\n-a\n+b\n", new() { ExpectedHash = "abc" });

        Assert.Equal(EditStatus.InvalidEdit, result.Status);
        Assert.Equal("a\n", Dir.ReadText("f.txt"));
    }

    [Fact]
    public async Task BeforeWrite_IsCalledOnce_WithEveryFile_ThenWrites()
    {
        Dir.WriteText("a.txt", "a\n");
        Dir.WriteText("b.txt", "b\n");
        List<EditResult> calls = [];

        var result = await Apply("--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n-a\n+A\n--- a/b.txt\n+++ b/b.txt\n@@ -1 +1 @@\n-b\n+B\n",
            new() { BeforeWrite = (preview, _) => { calls.Add(preview); return Task.FromResult(true); } });

        var call = Assert.Single(calls);
        Assert.Equal(2, call.Files.Count);
        Assert.Contains("+A", call.Diff);
        Assert.Contains("+B", call.Diff);
        Assert.Equal(EditStatus.Success, result.Status);
        Assert.Equal(("A\n", "B\n"), (Dir.ReadText("a.txt"), Dir.ReadText("b.txt")));
    }

    [Fact]
    public async Task BeforeWrite_Declining_IsRejected_AndNothingIsWritten()
    {
        Dir.WriteText("a.txt", "a\n");
        var before = Dir.Snapshot();

        var result = await Apply("--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n-a\n+A\n--- /dev/null\n+++ b/n.txt\n@@ -0,0 +1 @@\n+n\n",
            new() { BeforeWrite = (_, _) => Task.FromResult(false) });

        Assert.Equal(EditStatus.Rejected, result.Status);
        Assert.All(result.Files, f => Assert.Equal(EditStatus.Rejected, f.Status));
        Dir.AssertSnapshot(before);
    }

    [Fact]
    public async Task BeforeWrite_AnyFileChangedMeanwhile_IsStale_AndNothingIsWritten()
    {
        Dir.WriteText("a.txt", "a\n");
        Dir.WriteText("b.txt", "b\n");

        var result = await Apply("--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n-a\n+A\n--- a/b.txt\n+++ b/b.txt\n@@ -1 +1 @@\n-b\n+B\n",
            new() { BeforeWrite = (_, _) => { Dir.WriteText("b.txt", "changed\n"); return Task.FromResult(true); } });

        Assert.Equal(EditStatus.Stale, result.Status);
        Assert.Equal([EditStatus.Skipped, EditStatus.Stale], result.Files.Select(f => f.Status));
        Assert.Equal(("a\n", "changed\n"), (Dir.ReadText("a.txt"), Dir.ReadText("b.txt")));
    }

    // ---- Concurrency ----

    [Fact]
    public async Task ParallelPatchesOfOneFile_NoUpdateIsLost()
    {
        // Every patch targets the END line; as the file grows each applies at an offset (END stays unique).
        Dir.WriteText("f.txt", "START\nEND\n");

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() =>
            Editor.ApplyPatchAsync($"--- a/f.txt\n+++ b/f.txt\n@@ -2 +2,2 @@\n-END\n+line {i}\n+END\n", ct: Ct), Ct)));

        Assert.All(results, r => Assert.Equal(EditStatus.Success, r.Status));
        string text = Dir.ReadText("f.txt");
        Assert.All(Enumerable.Range(0, 20), i => Assert.Contains($"line {i}\n", text));
    }

    [Fact]
    public async Task ParallelPatchesOverOverlappingFiles_DoNotDeadlock()
    {
        foreach (var name in new[] { "a.txt", "b.txt", "c.txt" })
            Dir.WriteText(name, "0\n");

        // Each patch names the same files in a different order; locks are always taken in sorted order.
        string Patch(params string[] files) =>
            string.Concat(files.Select(f => $"--- a/{f}\n+++ b/{f}\n@@ -1 +1,2 @@\n 0\n+x\n"));
        string[] patches = [Patch("a.txt", "b.txt", "c.txt"), Patch("c.txt", "b.txt", "a.txt"), Patch("b.txt", "a.txt", "c.txt")];

        var all = Task.WhenAll(Enumerable.Range(0, 30).Select(i => Task.Run(() => Editor.ApplyPatchAsync(patches[i % 3], ct: Ct), Ct)));
        var results = await all.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.All(results, r => Assert.Equal(EditStatus.Success, r.Status));
        Assert.All(new[] { "a.txt", "b.txt", "c.txt" }, f => Assert.Equal(31, Dir.ReadText(f).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length));
    }
}
