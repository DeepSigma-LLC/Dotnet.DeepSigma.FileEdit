using System.Security.Cryptography;
using System.Text;

namespace DeepSigma.FileEdit.Test;

/// <summary>
/// A fresh directory under the system temp folder, deleted on dispose, with an editor rooted in it and helpers
/// for writing exact bytes and asserting a file was left unchanged.
/// </summary>
public sealed class TempDirectory : IDisposable
{
    public TempDirectory(long maxFileBytes = FileEditor.DefaultMaxFileBytes)
    {
        Root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DeepSigma.FileEdit.Test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Editor = new FileEditor(Root, maxFileBytes);
    }

    public string Root { get; }

    public FileEditor Editor { get; }

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public string Path(string relative) => System.IO.Path.Combine(Root, relative);

    public void WriteBytes(string relative, byte[] bytes)
    {
        string full = Path(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    /// <summary>Writes UTF-8 without a BOM, with the text exactly as given (no line-ending conversion).</summary>
    public void WriteText(string relative, string text) => WriteBytes(relative, Encoding.UTF8.GetBytes(text));

    public byte[] ReadBytes(string relative) => File.ReadAllBytes(Path(relative));

    public string ReadText(string relative) => Encoding.UTF8.GetString(ReadBytes(relative));

    public static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Asserts the file still has exactly <paramref name="before"/> as its bytes.</summary>
    public void AssertUnchanged(string relative, byte[] before) => Assert.Equal(before, ReadBytes(relative));

    /// <summary>Every file under the root and its bytes, to compare against later with <see cref="AssertSnapshot"/>.</summary>
    public Dictionary<string, byte[]> Snapshot() =>
        Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => System.IO.Path.GetRelativePath(Root, f), File.ReadAllBytes);

    /// <summary>Asserts that no file under the root was added, removed or changed since <paramref name="before"/>, and no temp files remain.</summary>
    public void AssertSnapshot(Dictionary<string, byte[]> before)
    {
        var after = Snapshot();
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        foreach (var (path, bytes) in before)
            Assert.Equal(bytes, after[path]);
        AssertNoTempFiles();
    }

    /// <summary>Asserts no temp files were left behind anywhere under the root.</summary>
    public void AssertNoTempFiles() =>
        Assert.Empty(Directory.EnumerateFiles(Root, "*.tmp", SearchOption.AllDirectories));

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
