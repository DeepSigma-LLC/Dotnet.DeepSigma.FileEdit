using System.Diagnostics.CodeAnalysis;

namespace DeepSigma.FileEdit.Internal;

/// <summary>A caller-supplied path, resolved against the editor's root and verified to be inside it.</summary>
/// <param name="FullPath">The absolute path.</param>
/// <param name="RelativePath">The path relative to the root, with '/' separators, as shown in results and diffs.</param>
internal readonly record struct RootedPath(string FullPath, string RelativePath)
{
    /// <summary>
    /// Resolves <paramref name="path"/> (relative to <paramref name="root"/>, or absolute) and checks that it names
    /// something strictly inside the root. The check is lexical: "..", absolute paths and other drives are caught,
    /// but symbolic links inside the root are not followed.
    /// </summary>
    public static bool TryResolve(string root, string path, out RootedPath resolved, [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(path);
        resolved = default;

        if (string.IsNullOrWhiteSpace(path))
        {
            error = "The path is empty.";
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path, root);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"'{path}' is not a valid path: {ex.Message}";
            return false;
        }

        string relative = Path.GetRelativePath(root, full);
        if (relative == ".")
        {
            error = $"'{path}' is the root directory, not a file.";
            return false;
        }
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            error = $"'{path}' is outside the root directory.";
            return false;
        }

        resolved = new RootedPath(full, relative.Replace(Path.DirectorySeparatorChar, '/'));
        error = null;
        return true;
    }
}
