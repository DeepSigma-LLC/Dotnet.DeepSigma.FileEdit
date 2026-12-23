using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;

namespace DeepSigma.FileEdit.Internal;

/// <summary>One line of a hunk: ' ' (context), '-' (removed) or '+' (added), and its text without the marker.</summary>
internal readonly record struct HunkLine(char Kind, string Text);

/// <summary>One "@@ -a,b +c,d @@" hunk.</summary>
/// <param name="OldStart">The first old line, 1-based; for an empty old range, the line it follows.</param>
/// <param name="OldCount">How many old lines (context and removed) the hunk has.</param>
/// <param name="Header">The "@@ ... @@" header, for messages.</param>
/// <param name="Lines">The hunk's lines, in order.</param>
/// <param name="OldNoNewline">"\ No newline at end of file" followed the hunk's last old line.</param>
/// <param name="NewNoNewline">"\ No newline at end of file" followed the hunk's last new line.</param>
internal sealed record Hunk(int OldStart, int OldCount, string Header, List<HunkLine> Lines, bool OldNoNewline, bool NewNoNewline)
{
    /// <summary>The lines the hunk expects to find: context and removed lines, in order. Computed once.</summary>
    public string[] OldLines => field ??= [.. Lines.Where(l => l.Kind != '+').Select(l => l.Text)];
}

/// <summary>One file's section of a patch. A null path is /dev/null: the file is created (old) or deleted (new).</summary>
internal sealed record FilePatch(string? OldPath, string? NewPath, List<Hunk> Hunks, int LineNumber)
{
    public string Path => NewPath ?? OldPath!;
}

/// <summary>
/// Parses unified diffs, including git's: "diff --git", "index" and mode lines are skipped, "a/" and "b/" prefixes
/// are removed, and "\ No newline at end of file" is understood. Each hunk's body is read by its line counts, so a
/// truncated hunk is reported rather than guessed at. A completely empty line inside a hunk is read as an empty
/// context line, since editors often strip the single space. Renames, copies and binary patches are rejected.
/// </summary>
internal static partial class PatchParser
{
    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")]
    private static partial Regex HunkHeader();

    public static bool TryParse(string patch, out List<FilePatch> files, [NotNullWhen(false)] out string? error)
    {
        files = [];
        string[] lines = patch.NormalizeNewlines("\n").Split('\n');
        int count = lines.Length > 0 && lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;

        for (int i = 0; i < count;)
        {
            string line = lines[i];
            if (IsFileHeader(lines, count, i))
            {
                int headerLine = i + 1;
                var (oldPath, newPath) = ParsePaths(line[4..], lines[i + 1][4..]);
                i += 2;

                List<Hunk> hunks = [];
                while (i < count && lines[i].StartsWith("@@", StringComparison.Ordinal))
                {
                    if (!TryParseHunk(lines, count, ref i, out var hunk, out error))
                        return false;
                    hunks.Add(hunk);

                    // A hunk line right after the counted body means the header's counts are wrong; ignoring it would
                    // silently drop part of the change. ("-- " is the signature line that ends git format-patch output.)
                    if (i < count && lines[i].Length > 0 && lines[i][0] is ' ' or '+' or '-' && lines[i] != "-- " && !IsFileHeader(lines, count, i))
                        return Fail($"line {i + 1}: hunk '{hunk.Header}' has more lines than its header says.", out error);
                }
                if (hunks.Count == 0 && oldPath is not null && newPath is not null)
                    return Fail($"line {headerLine}: the change to '{newPath}' has no hunks.", out error);
                files.Add(new FilePatch(oldPath, newPath, hunks, headerLine));
                continue;
            }

            if (line.StartsWith("@@", StringComparison.Ordinal))
                return Fail($"line {i + 1}: a hunk without a '---'/'+++' file header.", out error);
            if (line.StartsWith("rename from ", StringComparison.Ordinal) || line.StartsWith("copy from ", StringComparison.Ordinal))
                return Fail($"line {i + 1}: renames and copies are not supported.", out error);
            if (line.StartsWith("Binary files ", StringComparison.Ordinal) || line == "GIT binary patch")
                return Fail($"line {i + 1}: binary patches are not supported.", out error);
            i++; // preamble: "diff --git", "index", "new file mode", commit messages, ...
        }

        error = files.Count == 0 ? "The patch contains no file changes ('---'/'+++' headers)." : null;
        return error is null;
    }

    private static bool IsFileHeader(string[] lines, int count, int i) =>
        lines[i].StartsWith("--- ", StringComparison.Ordinal) && i + 1 < count && lines[i + 1].StartsWith("+++ ", StringComparison.Ordinal);

    private static bool TryParseHunk(string[] lines, int count, ref int i, [NotNullWhen(true)] out Hunk? hunk, [NotNullWhen(false)] out string? error)
    {
        hunk = null;
        int headerLine = i + 1;
        var match = HunkHeader().Match(lines[i]);
        if (!match.Success)
            return Fail($"line {headerLine}: malformed hunk header '{lines[i]}'.", out error);

        int oldStart = int.Parse(match.Groups[1].Value);
        int oldCount = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 1;
        int newCount = match.Groups[4].Success ? int.Parse(match.Groups[4].Value) : 1;
        string header = match.Value;
        if (oldCount == 0 && newCount == 0)
            return Fail($"line {headerLine}: hunk '{header}' is empty.", out error);
        i++;

        List<HunkLine> body = [];
        int oldLeft = oldCount, newLeft = newCount;
        bool oldNoNewline = false, newNoNewline = false;
        while (oldLeft > 0 || newLeft > 0 || (i < count && lines[i].StartsWith('\\')))
        {
            if (i >= count)
                return Fail($"line {headerLine}: hunk '{header}' ends early; {oldLeft} old and {newLeft} new line(s) are missing.", out error);

            string line = lines[i];
            char kind = line.Length == 0 ? ' ' : line[0];
            switch (kind)
            {
                case ' ' when oldLeft > 0 && newLeft > 0:
                    oldLeft--; newLeft--;
                    break;
                case '-' when oldLeft > 0:
                    oldLeft--;
                    break;
                case '+' when newLeft > 0:
                    newLeft--;
                    break;
                case '\\' when body.Count > 0:
                    char previous = body[^1].Kind;
                    oldNoNewline |= previous != '+';
                    newNoNewline |= previous != '-';
                    i++;
                    continue;
                case ' ' or '-' or '+' or '\\':
                    return Fail($"line {i + 1}: hunk '{header}' has more lines than its header says.", out error);
                default:
                    return Fail($"line {i + 1}: unexpected line in hunk '{header}'; hunk lines start with ' ', '-', '+' or '\\'.", out error);
            }
            body.Add(new HunkLine(kind, line.Length == 0 ? "" : line[1..]));
            i++;
        }

        hunk = new Hunk(oldStart, oldCount, header, body, oldNoNewline, newNoNewline);
        error = null;
        return true;
    }

    /// <summary>
    /// Reads the paths from "--- " and "+++ " lines: drops a tab-separated timestamp, unquotes git-quoted paths,
    /// maps /dev/null to null, and removes git's "a/" and "b/" prefixes when both paths have them.
    /// </summary>
    private static (string? Old, string? New) ParsePaths(string oldField, string newField)
    {
        string? oldPath = ParsePath(oldField), newPath = ParsePath(newField);
        bool prefixed = (oldPath is null || oldPath.StartsWith("a/", StringComparison.Ordinal))
                        && (newPath is null || newPath.StartsWith("b/", StringComparison.Ordinal));
        return prefixed ? (oldPath?[2..], newPath?[2..]) : (oldPath, newPath);
    }

    private static string? ParsePath(string field)
    {
        int tab = field.IndexOf('\t');
        string path = (tab >= 0 ? field[..tab] : field).Trim();
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
            path = Unquote(path[1..^1]);
        return path == "/dev/null" ? null : path;
    }

    /// <summary>Undoes git's C-style path quoting, where non-ASCII characters appear as octal UTF-8 bytes ("\303\251").</summary>
    private static string Unquote(string quoted)
    {
        List<byte> bytes = [];
        int runStart = 0; // start of the current run of ordinary characters
        for (int i = 0; i < quoted.Length; i++)
        {
            if (quoted[i] != '\\' || i + 1 == quoted.Length)
                continue;

            bytes.AddRange(Encoding.UTF8.GetBytes(quoted[runStart..i]));
            if (i + 3 < quoted.Length && IsOctal(quoted[i + 1]) && IsOctal(quoted[i + 2]) && IsOctal(quoted[i + 3]))
            {
                bytes.Add((byte)((quoted[i + 1] - '0') * 64 + (quoted[i + 2] - '0') * 8 + (quoted[i + 3] - '0')));
                i += 3;
            }
            else
            {
                char escaped = quoted[++i] switch { 't' => '\t', 'n' => '\n', 'r' => '\r', var other => other };
                bytes.AddRange(Encoding.UTF8.GetBytes(escaped.ToString()));
            }
            runStart = i + 1;
        }
        bytes.AddRange(Encoding.UTF8.GetBytes(quoted[runStart..]));
        return Encoding.UTF8.GetString([.. bytes]);

        static bool IsOctal(char c) => c is >= '0' and <= '7';
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}
