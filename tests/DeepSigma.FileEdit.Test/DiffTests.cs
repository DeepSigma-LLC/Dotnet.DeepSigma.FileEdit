namespace DeepSigma.FileEdit.Test;

/// <summary>Exact diff output, produced through dry runs on real files.</summary>
public sealed class DiffTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private static CancellationToken Ct => TempDirectory.Ct;
    private static readonly EditOptions DryRun = new() { DryRun = true };

    public void Dispose() => _dir.Dispose();

    private static string Numbered(int count) => string.Concat(Enumerable.Range(1, count).Select(i => $"{i}\n"));

    private async Task<string> ReplaceDiff(string file, string oldText, string newText, bool all = false)
    {
        _dir.WriteText("f.txt", file);
        var result = await _dir.Editor.ReplaceAsync("f.txt", oldText, newText, all, DryRun, Ct);
        Assert.Equal(EditStatus.Success, result.Status);
        return result.Diff!;
    }

    [Fact]
    public async Task MiddleChange_HasThreeLinesOfContext()
    {
        string diff = await ReplaceDiff(Numbered(10), "5\n", "five\n");

        Assert.Equal("""
            --- a/f.txt
            +++ b/f.txt
            @@ -2,7 +2,7 @@
             2
             3
             4
            -5
            +five
             6
             7
             8

            """.ReplaceLineEndings("\n"), diff);
    }

    [Fact]
    public async Task FirstLineChange_ContextIsClippedAtTheStart()
    {
        string diff = await ReplaceDiff(Numbered(10), "1\n2", "one\n2");

        Assert.Equal("--- a/f.txt\n+++ b/f.txt\n@@ -1,4 +1,4 @@\n-1\n+one\n 2\n 3\n 4\n", diff);
    }

    [Fact]
    public async Task DistantChanges_AreSeparateHunks_AndLaterHunksAccountForAddedLines()
    {
        string file = string.Concat(Enumerable.Range(1, 20).Select(i => i is 2 or 18 ? "x\n" : $"l{i}\n"));

        string diff = await ReplaceDiff(file, "x\n", "y\nz\n", all: true);

        Assert.Equal("""
            --- a/f.txt
            +++ b/f.txt
            @@ -1,5 +1,6 @@
             l1
            -x
            +y
            +z
             l3
             l4
             l5
            @@ -15,6 +16,7 @@
             l15
             l16
             l17
            -x
            +y
            +z
             l19
             l20

            """.ReplaceLineEndings("\n"), diff);
    }

    [Fact]
    public async Task NearbyChanges_ShareOneHunk()
    {
        string file = string.Concat(Enumerable.Range(1, 12).Select(i => i is 2 or 8 ? "x\n" : $"l{i}\n"));

        string diff = await ReplaceDiff(file, "x", "y", all: true);

        Assert.Equal(1, diff.Split('\n').Count(l => l.StartsWith("@@")));
        Assert.Contains("@@ -1,11 +1,11 @@", diff);
    }

    [Fact]
    public async Task DeletedLines()
    {
        string diff = await ReplaceDiff(Numbered(10), "5\n6\n", "");

        Assert.Equal("--- a/f.txt\n+++ b/f.txt\n@@ -2,8 +2,6 @@\n 2\n 3\n 4\n-5\n-6\n 7\n 8\n 9\n", diff);
    }

    [Fact]
    public async Task InsertionInsideALine_ShowsTheWholeLine()
    {
        string diff = await ReplaceDiff("alpha beta\n", "alpha ", "alpha gamma ");

        Assert.Equal("--- a/f.txt\n+++ b/f.txt\n@@ -1,1 +1,1 @@\n-alpha beta\n+alpha gamma beta\n", diff);
    }

    [Fact]
    public async Task NoFinalNewline_IsMarked()
    {
        string diff = await ReplaceDiff("a\nb\nc", "c", "C");

        Assert.Equal("""
            --- a/f.txt
            +++ b/f.txt
            @@ -1,3 +1,3 @@
             a
             b
            -c
            \ No newline at end of file
            +C
            \ No newline at end of file

            """.ReplaceLineEndings("\n"), diff);
    }

    [Fact]
    public async Task AddingAFinalNewline_IsAChange()
    {
        _dir.WriteText("f.txt", "a");

        var result = await _dir.Editor.OverwriteAsync("f.txt", "a\n", DryRun, Ct);

        Assert.Equal("--- a/f.txt\n+++ b/f.txt\n@@ -1,1 +1,1 @@\n-a\n\\ No newline at end of file\n+a\n", result.Diff);
    }

    [Fact]
    public async Task AppendingAfterALastLineWithoutNewline_RewritesThatLine()
    {
        string diff = await ReplaceDiff("a\nb", "b", "b\nc");

        Assert.Equal("--- a/f.txt\n+++ b/f.txt\n@@ -1,2 +1,3 @@\n a\n-b\n\\ No newline at end of file\n+b\n+c\n\\ No newline at end of file\n", diff);
    }

    [Fact]
    public async Task CrlfFile_DiffLinesHaveNoCarriageReturns()
    {
        string diff = await ReplaceDiff("a\r\nb\r\nc\r\n", "b", "B");

        Assert.Equal("--- a/f.txt\n+++ b/f.txt\n@@ -1,3 +1,3 @@\n a\n-b\n+B\n c\n", diff);
    }

    [Fact]
    public async Task Overwrite_ShowsOnlyTheLinesThatChanged()
    {
        _dir.WriteText("f.txt", Numbered(10));

        var result = await _dir.Editor.OverwriteAsync("f.txt", Numbered(10).Replace("5\n", "five\n"), DryRun, Ct);

        Assert.Contains("@@ -2,7 +2,7 @@\n 2\n 3\n 4\n-5\n+five\n 6\n 7\n 8\n", result.Diff);
    }

    [Fact]
    public async Task Overwrite_OfAnEmptyFile()
    {
        _dir.WriteText("f.txt", "");

        var result = await _dir.Editor.OverwriteAsync("f.txt", "a\nb\n", DryRun, Ct);

        Assert.Equal("--- a/f.txt\n+++ b/f.txt\n@@ -0,0 +1,2 @@\n+a\n+b\n", result.Diff);
    }

    [Fact]
    public async Task Create_OfAnEmptyFile_HasHeadersOnly()
    {
        var result = await _dir.Editor.CreateAsync("e.txt", "", DryRun, Ct);

        Assert.Equal("--- /dev/null\n+++ b/e.txt\n", result.Diff);
    }

    [Fact]
    public async Task PathsInHeaders_UseForwardSlashes()
    {
        var result = await _dir.Editor.CreateAsync(Path.Combine("src", "deep", "f.txt"), "x", DryRun, Ct);

        Assert.StartsWith("--- /dev/null\n+++ b/src/deep/f.txt\n", result.Diff);
    }
}
