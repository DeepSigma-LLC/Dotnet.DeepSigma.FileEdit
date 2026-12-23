using System.Security.Cryptography;

namespace DeepSigma.FileEdit.Internal;

/// <summary>A file read and decoded under its lock, with what is needed to write it back the same way.</summary>
/// <param name="Document">The decoded text.</param>
/// <param name="Hash">The SHA-256 of the bytes as read.</param>
/// <param name="UnixMode">The file's permission bits, to restore on write. Null on Windows.</param>
internal sealed record LoadedFile(TextDocument Document, string Hash, UnixFileMode? UnixMode);

/// <summary>Either the loaded file, or the result explaining why it could not be loaded.</summary>
internal union LoadOutcome(LoadedFile, EditResult);

/// <summary>
/// The only code that touches the disk: one read path and one write path, shared by every operation.
/// Callers hold the path's lock. Reads return failures as results; write exceptions propagate and
/// <see cref="FileEditor"/> turns them into results.
/// </summary>
internal static class FileStore
{
    /// <summary>The lowercase hex SHA-256 of <paramref name="bytes"/>.</summary>
    public static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Reads and decodes the file, enforcing the size limit. Expected failures are returned as results.</summary>
    public static async Task<LoadOutcome> LoadAsync(RootedPath target, long maxBytes, CancellationToken ct)
    {
        if (Directory.Exists(target.FullPath))
            return Fail(EditStatus.InvalidEdit, $"'{target.RelativePath}' is a directory, not a file.", target);

        byte[] bytes;
        try
        {
            // FileShare.Delete so that a concurrent replace by another process is not blocked by this read.
            await using var stream = new FileStream(target.FullPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous);
            if (stream.Length > maxBytes)
                return TooLarge(target, stream.Length, maxBytes);

            bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
            if (await stream.ReadAsync(new byte[1], ct).ConfigureAwait(false) != 0) // grew while being read
                return Fail(EditStatus.IoError, $"'{target.RelativePath}' changed while it was being read.", target);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Fail(EditStatus.NotFound, $"'{target.RelativePath}' does not exist.", target);
        }
        catch (EndOfStreamException)
        {
            return Fail(EditStatus.IoError, $"'{target.RelativePath}' changed while it was being read.", target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(EditStatus.IoError, $"Could not read '{target.RelativePath}': {ex.Message}", target);
        }

        if (!TextDocument.TryDecode(bytes, out var document, out var error))
            return Fail(EditStatus.Unsupported, $"'{target.RelativePath}': {error}", target);

        UnixFileMode? mode = OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(target.FullPath);
        return new LoadedFile(document, Hash(bytes), mode);
    }

    /// <summary>
    /// The file's current hash, or null if it does not exist. Used to recheck a file after BeforeWrite ran without
    /// the lock. I/O errors propagate.
    /// </summary>
    public static async Task<string?> HashIfExistsAsync(RootedPath target, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(target.FullPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous);
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> to a temp file in the same directory, flushes it to disk, then moves it over
    /// the target, so readers see either the old file or the new one, never a partial write.
    /// With <paramref name="createNew"/>, the move fails if the target exists (an <see cref="IOException"/>),
    /// which also catches a file created by another process after the caller checked.
    /// </summary>
    public static async Task WriteAsync(RootedPath target, byte[] bytes, UnixFileMode? unixMode, bool createNew, CancellationToken ct)
    {
        string directory = Path.GetDirectoryName(target.FullPath)!;
        if (createNew)
            Directory.CreateDirectory(directory);

        string temp = Path.Combine(directory, $".{Path.GetFileName(target.FullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 1, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            if (unixMode is { } mode && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, mode);

            ct.ThrowIfCancellationRequested(); // last point at which cancelling leaves the target untouched
            File.Move(temp, target.FullPath, overwrite: !createNew);
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Deletes the file. I/O exceptions propagate.</summary>
    public static void Delete(RootedPath target) => File.Delete(target.FullPath);

    public static EditResult TooLarge(RootedPath target, long size, long maxBytes) =>
        Fail(EditStatus.TooLarge, $"'{target.RelativePath}' would be {size:N0} bytes; the limit is {maxBytes:N0}.", target);

    public static EditResult Fail(EditStatus status, string message, RootedPath target) =>
        new(status, message) { Path = target.RelativePath };
}
