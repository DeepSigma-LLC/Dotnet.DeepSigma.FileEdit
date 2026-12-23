using DeepSigma.FileEdit.Internal;

namespace DeepSigma.FileEdit;

/// <summary>
/// Reads and edits text files under a root directory. Edits preserve each file's encoding, byte-order mark,
/// line endings, final newline and Unix file mode, and are written through a temp file so a file is never left
/// half-written. Operations on the same file are serialized within the process; different files proceed in parallel.
/// Expected failures are returned as an <see cref="EditResult"/> status, and on any failure the file is unchanged.
/// </summary>
public sealed class FileEditor
{
    /// <summary>The default for <see cref="MaxFileBytes"/>: 10 MiB.</summary>
    public const long DefaultMaxFileBytes = 10 * 1024 * 1024;

    private readonly EditPipeline _pipeline;

    /// <summary>Creates an editor for files under <paramref name="root"/>.</summary>
    /// <param name="root">The directory that every path is resolved against and must stay inside. It must exist.</param>
    /// <param name="maxFileBytes">The largest file, in bytes, that may be read or produced by an edit.</param>
    /// <exception cref="DirectoryNotFoundException"><paramref name="root"/> does not exist.</exception>
    public FileEditor(string root, long maxFileBytes = DefaultMaxFileBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFileBytes);

        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Directory.Exists(Root))
            throw new DirectoryNotFoundException($"The root directory '{Root}' does not exist.");
        _pipeline = new EditPipeline(maxFileBytes);
    }

    /// <summary>The absolute root directory.</summary>
    public string Root { get; }

    /// <summary>The largest file, in bytes, that may be read or produced by an edit.</summary>
    public long MaxFileBytes => _pipeline.MaxFileBytes;

    /// <summary>
    /// Reads a file, or a range of its lines, exactly as the editor sees it: decoded the same way and numbered the
    /// same way as line edits. <see cref="EditResult.Hash"/> is always the hash of the whole file.
    /// </summary>
    /// <param name="path">The file, relative to <see cref="Root"/> or absolute inside it.</param>
    /// <param name="startLine">The first line to read (1-based). Null reads from the start.</param>
    /// <param name="endLine">The last line to read (inclusive). Null, or a line past the end, reads to the end.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>
    /// On success, <see cref="EditResult.Content"/> holds the lines with their original line endings and
    /// <see cref="EditResult.TotalLines"/> the length of the whole file.
    /// </returns>
    public Task<EditResult> ReadAsync(string path, int? startLine = null, int? endLine = null, CancellationToken ct = default) =>
        RootedPath.TryResolve(Root, path, out var target, out var pathError)
            ? RangeReader.ReadAsync(target, startLine, endLine, MaxFileBytes, ct)
            : Task.FromResult(EditResult.InvalidPath(pathError, path));

    /// <summary>Creates a new file, encoded as UTF-8 without a BOM, with <paramref name="content"/> exactly as given.</summary>
    /// <param name="path">The file to create, relative to <see cref="Root"/> or absolute inside it. Missing parent directories are created.</param>
    /// <param name="content">The file's text.</param>
    /// <param name="options">Dry run and BeforeWrite apply; ExpectedHash is not supported (there is no file yet).</param>
    /// <param name="ct">Cancels the operation; the file is not created if cancelled before the final move.</param>
    /// <returns><see cref="EditStatus.AlreadyExists"/> if the file exists.</returns>
    public Task<EditResult> CreateAsync(string path, string content, EditOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return EditOneAsync(path, ChangeKind.Create, options, ct, (target, _) =>
            new EditPlan([new TextSpan(0, 0, content)], $"Created '{target.RelativePath}'."));
    }

    /// <summary>
    /// Replaces the whole text of an existing file. The file keeps its encoding, BOM and Unix file mode, and line
    /// endings in <paramref name="content"/> are converted to the file's most common line ending. Whether the file
    /// ends with a newline follows <paramref name="content"/>.
    /// </summary>
    /// <param name="path">The file, relative to <see cref="Root"/> or absolute inside it.</param>
    /// <param name="content">The new text.</param>
    /// <param name="options">Dry run, expected hash and BeforeWrite.</param>
    /// <param name="ct">Cancels the operation; the file is unchanged if cancelled before the final move.</param>
    /// <returns><see cref="EditStatus.NotFound"/> if the file does not exist; use <see cref="CreateAsync"/> for new files.</returns>
    public Task<EditResult> OverwriteAsync(string path, string content, EditOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return EditOneAsync(path, ChangeKind.Modify, options, ct, (target, document) =>
            new EditPlan([new TextSpan(0, document.Text.Length, content.NormalizeNewlines(document.DominantNewline))],
                $"Overwrote '{target.RelativePath}'."));
    }

    /// <summary>
    /// Replaces <paramref name="oldText"/> with <paramref name="newText"/>. The match is exact, including
    /// whitespace; only line endings are normalized, so "\n" in <paramref name="oldText"/> also matches "\r\n" in
    /// the file. Line endings in <paramref name="newText"/> are converted to the file's most common line ending.
    /// </summary>
    /// <param name="path">The file, relative to <see cref="Root"/> or absolute inside it.</param>
    /// <param name="oldText">The text to find. Must not be empty.</param>
    /// <param name="newText">The replacement. May be empty, to delete the text.</param>
    /// <param name="replaceAll">Replace every occurrence. Otherwise the text must occur exactly once.</param>
    /// <param name="options">Dry run, expected hash and BeforeWrite.</param>
    /// <param name="ct">Cancels the operation; the file is unchanged if cancelled before the final move.</param>
    /// <returns>
    /// <see cref="EditStatus.NoMatch"/> if the text is not found; <see cref="EditStatus.Ambiguous"/>, with the
    /// match count and line numbers in the message, if it occurs more than once without <paramref name="replaceAll"/>.
    /// </returns>
    public Task<EditResult> ReplaceAsync(string path, string oldText, string newText, bool replaceAll = false,
        EditOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(oldText);
        ArgumentNullException.ThrowIfNull(newText);
        return EditOneAsync(path, ChangeKind.Modify, options, ct, (target, document) =>
            oldText.Length == 0
                ? EditResult.Invalid("The text to replace is empty.", target)
                : ReplacePlanner.Plan(target, document, oldText, newText, replaceAll));
    }

    /// <summary>
    /// Applies a batch of line inserts, replaces and deletes in one read and one write. All line numbers refer to the
    /// file before the batch. Edits may not overlap (an insert may sit just before or just after a replaced range, not
    /// inside it). If any edit is invalid or its expected text does not match, nothing is applied.
    /// </summary>
    /// <param name="path">The file, relative to <see cref="Root"/> or absolute inside it.</param>
    /// <param name="edits">The edits; see <see cref="LineEdit"/>.</param>
    /// <param name="options">Dry run, expected hash and BeforeWrite.</param>
    /// <param name="ct">Cancels the operation; the file is unchanged if cancelled before the final move.</param>
    /// <returns>
    /// <see cref="EditStatus.InvalidEdit"/> for a bad line number, a malformed edit or overlapping edits (the message
    /// names them as edits[i]); <see cref="EditStatus.NoMatch"/> when expected text differs, with the actual text.
    /// </returns>
    public Task<EditResult> EditLinesAsync(string path, IReadOnlyList<LineEdit> edits, EditOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(edits);
        return EditOneAsync(path, ChangeKind.Modify, options, ct, (target, document) => LinePlanner.Plan(target, document, edits));
    }

    /// <summary>
    /// Applies a unified diff (as produced by <c>diff -u</c>, <c>git diff</c>, or this library's own diffs) that may
    /// create, modify and delete several files. Every file is checked before any is written: if one fails, nothing is
    /// written. Writes are not atomic across files; if writing one fails, the files before it stay written and the
    /// rest are not attempted, and <see cref="EditResult.Files"/> reports each file.
    /// <para>
    /// Each hunk's context and removed lines must match exactly (line endings aside). A hunk applies at its stated
    /// line, or, if the file has shifted, at another line only when those lines match at exactly one place. Each
    /// file keeps its encoding, BOM, line endings and Unix mode; new files are UTF-8 without a BOM. A file is deleted
    /// only if the patch's removed lines are its whole content. Renames, copies and binary patches are rejected.
    /// </para>
    /// </summary>
    /// <param name="patch">The unified diff. Paths are relative to <see cref="Root"/>; git's a/ and b/ prefixes are removed.</param>
    /// <param name="options">
    /// Dry run and BeforeWrite apply to the whole patch: BeforeWrite is called once, with the combined diff and a
    /// preview per file, and after it every file is rechecked. ExpectedHash is not supported (a patch can touch
    /// several files; its context lines guard against stale content instead).
    /// </param>
    /// <param name="ct">Cancels the operation while files are being checked; once writing starts, it finishes.</param>
    /// <returns>
    /// The overall outcome, with one result per file in <see cref="EditResult.Files"/> (in patch order) and, when
    /// needed, the combined diff. A malformed patch is <see cref="EditStatus.InvalidEdit"/> with the line number.
    /// When validation fails, the overall status is the first failing file's status and the valid files are
    /// <see cref="EditStatus.Skipped"/>.
    /// </returns>
    public Task<EditResult> ApplyPatchAsync(string patch, EditOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(patch);
        return PatchApplier.ApplyAsync(_pipeline, Root, patch, options ?? EditOptions.None, ct);
    }

    /// <summary>Runs a single-file edit through the shared pipeline: a batch of one.</summary>
    private async Task<EditResult> EditOneAsync(string path, ChangeKind kind, EditOptions? options, CancellationToken ct,
        Func<RootedPath, TextDocument, Outcome<EditPlan>> plan)
    {
        options ??= EditOptions.None;
        if (!RootedPath.TryResolve(Root, path, out var target, out var pathError))
            return EditResult.InvalidPath(pathError, path);
        if (kind == ChangeKind.Create && options.ExpectedHash is not null)
            return EditResult.Invalid("ExpectedHash cannot be used when creating a file.", target);

        var batch = await _pipeline.RunAsync([new EditRequest(target, kind, plan, options.ExpectedHash)], options, previews => previews[0], ct)
            .ConfigureAwait(false);
        return batch.Files[0];
    }
}
