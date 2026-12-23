using System.Diagnostics.CodeAnalysis;
using System.Text;
using DeepSigma.FileEdit.Internal;

namespace DeepSigma.FileEdit;

/// <summary>
/// Reads and edits text files under a root directory. Edits preserve each file's encoding, byte-order mark,
/// line endings, final newline and Unix file mode, and are written through a temp file so a file is never left
/// half-written. Operations on the same file are serialized within the process; different files proceed in parallel.
/// Expected failures are returned as an <see cref="EditResult"/> status, and on any failure the file is unchanged.
/// </summary>
public sealed partial class FileEditor
{
    /// <summary>The default for <see cref="MaxFileBytes"/>: 10 MiB.</summary>
    public const long DefaultMaxFileBytes = 10 * 1024 * 1024;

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
        MaxFileBytes = maxFileBytes;
    }

    /// <summary>The absolute root directory.</summary>
    public string Root { get; }

    /// <summary>The largest file, in bytes, that may be read or produced by an edit.</summary>
    public long MaxFileBytes { get; }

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
    public async Task<EditResult> ReadAsync(string path, int? startLine = null, int? endLine = null, CancellationToken ct = default)
    {
        if (!RootedPath.TryResolve(Root, path, out var target, out var pathError))
            return Invalid(pathError, path);
        if (startLine < 1)
            return FileStore.Fail(EditStatus.InvalidEdit, $"startLine must be 1 or more, not {startLine}.", target);
        if (endLine < (startLine ?? 1))
            return FileStore.Fail(EditStatus.InvalidEdit, $"endLine ({endLine}) is before startLine ({startLine ?? 1}).", target);

        using (await PathLocks.AcquireAsync(target.FullPath, ct).ConfigureAwait(false))
        {
            return (await FileStore.LoadAsync(target, MaxFileBytes, ct).ConfigureAwait(false)) switch
            {
                EditResult failure => failure,
                LoadedFile file => Slice(target, file, startLine, endLine),
            };
        }
    }

    /// <summary>Creates a new file, encoded as UTF-8 without a BOM, with <paramref name="content"/> exactly as given.</summary>
    /// <param name="path">The file to create, relative to <see cref="Root"/> or absolute inside it. Missing parent directories are created.</param>
    /// <param name="content">The file's text.</param>
    /// <param name="options">Dry run and BeforeWrite apply; ExpectedHash is not supported (there is no file yet).</param>
    /// <param name="ct">Cancels the operation; the file is not created if cancelled before the final move.</param>
    /// <returns><see cref="EditStatus.AlreadyExists"/> if the file exists.</returns>
    public Task<EditResult> CreateAsync(string path, string content, EditOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return EditAsync(path, options, create: true, ct, (target, _) =>
            InvalidText(content, target) is { } invalid ? invalid
            : new EditPlan([new TextSpan(0, 0, content)], $"Created '{target.RelativePath}'."));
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
        return EditAsync(path, options, create: false, ct, (target, document) =>
            InvalidText(content, target) is { } invalid ? invalid
            : new EditPlan(
                [new TextSpan(0, document.Text.Length, TextDocument.NormalizeNewlines(content, document.DominantNewline))],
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
        return EditAsync(path, options, create: false, ct, (target, document) =>
            oldText.Length == 0 ? FileStore.Fail(EditStatus.InvalidEdit, "The text to replace is empty.", target)
            : InvalidText(newText, target) ?? ReplacePlanner.Plan(target, document, oldText, newText, replaceAll));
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
        return EditAsync(path, options, create: false, ct, (target, document) => LinePlanner.Plan(target, document, edits));
    }

    /// <summary>
    /// The shared single-file edit pipeline. Under the path's lock: prepare the change (load, check the expected hash,
    /// plan, apply the spans with the one shared function, encode), then return it as a dry run or write it. With
    /// BeforeWrite, the lock is released while it runs, then retaken and the file's hash rechecked before writing.
    /// </summary>
    private async Task<EditResult> EditAsync(string path, EditOptions? options, bool create, CancellationToken ct,
        Func<RootedPath, TextDocument, PlanOutcome> plan)
    {
        options ??= EditOptions.None;
        if (!RootedPath.TryResolve(Root, path, out var target, out var pathError))
            return Invalid(pathError, path);
        if (create && options.ExpectedHash is not null)
            return FileStore.Fail(EditStatus.InvalidEdit, "ExpectedHash cannot be used when creating a file.", target);

        bool needDiff = options.DryRun || options.BeforeWrite is not null;
        PrepareOutcome prepared;
        using (await PathLocks.AcquireAsync(target.FullPath, ct).ConfigureAwait(false))
        {
            prepared = await PrepareAsync(target, create ? ChangeKind.Create : ChangeKind.Modify, plan, needDiff, options.ExpectedHash, ct)
                .ConfigureAwait(false);
            if (prepared is PendingWrite ready)
            {
                if (options.DryRun)
                    return AsDryRun(ready.Preview);
                if (options.BeforeWrite is null)
                    return await WriteAsync(ready).ConfigureAwait(false);
            }
        }

        return prepared switch
        {
            EditResult done => done,
            PendingWrite pending => await ConfirmAndWriteAsync(pending, options.BeforeWrite!, ct).ConfigureAwait(false),
        };
    }

    private async Task<EditResult> ConfirmAndWriteAsync(PendingWrite pending, Func<EditResult, CancellationToken, Task<bool>> beforeWrite, CancellationToken ct)
    {
        if (!await beforeWrite(pending.Preview, ct).ConfigureAwait(false))
            return AsRejected(pending.Preview);

        using (await PathLocks.AcquireAsync(pending.Target.FullPath, ct).ConfigureAwait(false))
            return await RecheckAsync(pending, ct).ConfigureAwait(false) ?? await WriteAsync(pending).ConfigureAwait(false);
    }

    /// <summary>
    /// Prepares one file's change without writing it. The caller holds the path's lock. Returns the pending write, or
    /// a result: a failure, or a success when the change would leave the file exactly as it is.
    /// </summary>
    private async Task<PrepareOutcome> PrepareAsync(RootedPath target, ChangeKind kind, Func<RootedPath, TextDocument, PlanOutcome> plan,
        bool needDiff, string? expectedHash, CancellationToken ct)
    {
        LoadedFile? file = null;
        TextDocument document;
        if (kind == ChangeKind.Create)
        {
            if (File.Exists(target.FullPath) || Directory.Exists(target.FullPath))
                return AlreadyExists(target);
            document = TextDocument.ForNewFile("");
        }
        else
        {
            var loaded = await FileStore.LoadAsync(target, MaxFileBytes, ct).ConfigureAwait(false);
            if (loaded is not LoadedFile loadedFile)
                return (EditResult)loaded.Value!;
            file = loadedFile;
            document = file.Document;
            if (expectedHash is not null && !string.Equals(expectedHash, file.Hash, StringComparison.OrdinalIgnoreCase))
                return Stale(target, file.Hash, "since the expected hash was taken");
        }

        var planned = plan(target, document);
        if (planned is not EditPlan edit)
            return (EditResult)planned.Value!;

        if (!Spans.TryApply(document.Text, edit.Spans, out string newText, out var sorted, out var spanError))
            return FileStore.Fail(EditStatus.InvalidEdit, spanError, target);

        byte[] bytes = [];
        string? newHash = null;
        if (kind != ChangeKind.Delete)
        {
            if (!TryEncode(document, newText, target, out bytes, out var encodeFailure))
                return encodeFailure;
            newHash = FileStore.Hash(bytes);
            if (file is not null && newHash == file.Hash)
                return new EditResult(EditStatus.Success, $"No changes; '{target.RelativePath}' was left untouched.", file.Hash, needDiff ? "" : null)
                    { Path = target.RelativePath };
        }

        string? diff = needDiff
            ? UnifiedDiff.Build(target.RelativePath, document.Text, sorted, oldExists: kind != ChangeKind.Create, newExists: kind != ChangeKind.Delete)
            : null;
        return new PendingWrite(target, kind, file, bytes, newHash,
            new EditResult(EditStatus.Success, edit.Message, file?.Hash, diff) { Path = target.RelativePath });
    }

    /// <summary>
    /// After BeforeWrite ran without the lock: checks, under the lock again, that the file is as it was when the change
    /// was prepared. Returns the failure, or null if the write may go ahead.
    /// </summary>
    private static async Task<EditResult?> RecheckAsync(PendingWrite pending, CancellationToken ct)
    {
        var target = pending.Target;
        string? current;
        try
        {
            current = await FileStore.HashIfExistsAsync(target, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return FileStore.Fail(EditStatus.IoError, $"Could not recheck '{target.RelativePath}': {ex.Message}", target);
        }

        if (pending.File is null)
            return current is null ? null : AlreadyExists(target);
        if (current is null)
            return FileStore.Fail(EditStatus.NotFound, $"'{target.RelativePath}' was deleted while BeforeWrite was running.", target);
        return current == pending.File.Hash ? null : Stale(target, current, "while BeforeWrite was running");
    }

    /// <summary>
    /// The one write path: temp file then replace, or delete. The caller holds the path's lock. Not cancellable: once
    /// a write starts it finishes, so a multi-file patch is never cut off between files without a report.
    /// </summary>
    private static async Task<EditResult> WriteAsync(PendingWrite pending)
    {
        var target = pending.Target;
        bool create = pending.Kind == ChangeKind.Create;
        try
        {
            if (pending.Kind == ChangeKind.Delete)
                FileStore.Delete(target);
            else
                await FileStore.WriteAsync(target, pending.Bytes, pending.File?.UnixMode, createNew: create, CancellationToken.None).ConfigureAwait(false);
        }
        catch (IOException) when (create && File.Exists(target.FullPath))
        {
            return AlreadyExists(target); // created by another process after the check
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            string verb = pending.Kind == ChangeKind.Delete ? "delete" : "write";
            return FileStore.Fail(EditStatus.IoError, $"Could not {verb} '{target.RelativePath}': {ex.Message}", target);
        }
        return pending.Preview with { Hash = pending.NewHash };
    }

    private static EditResult AsDryRun(EditResult preview) =>
        preview with { Message = $"Dry run, nothing written. {preview.Message}" };

    private static EditResult AsRejected(EditResult preview) =>
        preview with { Status = EditStatus.Rejected, Message = "BeforeWrite rejected the change; nothing was written." };

    private bool TryEncode(TextDocument document, string text, RootedPath target, out byte[] bytes, [NotNullWhen(false)] out EditResult? failure)
    {
        try
        {
            bytes = document.Encode(text);
        }
        catch (EncoderFallbackException)
        {
            bytes = [];
            failure = FileStore.Fail(EditStatus.InvalidEdit, "The new text contains invalid Unicode (an unpaired surrogate).", target);
            return false;
        }

        failure = bytes.LongLength > MaxFileBytes ? FileStore.TooLarge(target, bytes.LongLength, MaxFileBytes) : null;
        return failure is null;
    }

    private static EditResult Slice(RootedPath target, LoadedFile file, int? startLine, int? endLine)
    {
        var document = file.Document;
        int total = document.LineCount;

        if (startLine is null && endLine is null)
            return Read(document.Text, $"Read {Lines(total)}.");

        int start = startLine ?? 1;
        if (start > Math.Max(total, 1))
            return FileStore.Fail(EditStatus.InvalidEdit, $"startLine {start} is past the end of '{target.RelativePath}', which has {Lines(total)}.", target);
        if (total == 0)
            return Read("", "Read 0 lines; the file is empty.");

        int end = Math.Min(endLine ?? total, total);
        string content = document.Text[document.LineStart(start)..document.LineEnd(end)];
        return Read(content, $"Read lines {start}-{end} of {total}.");

        EditResult Read(string content, string message) =>
            new(EditStatus.Success, message, file.Hash) { Path = target.RelativePath, Content = content, TotalLines = total };
    }

    /// <summary>Rejects text this library would refuse to read back: NUL characters mark a file as binary.</summary>
    private static EditResult? InvalidText(string text, RootedPath target) =>
        text.Contains('\0')
            ? FileStore.Fail(EditStatus.InvalidEdit, "The new text contains NUL characters; this library only writes text files.", target)
            : null;

    private static EditResult Stale(RootedPath target, string currentHash, string when) =>
        new(EditStatus.Stale, $"'{target.RelativePath}' has changed {when}; read it again before editing.", currentHash)
            { Path = target.RelativePath };

    private static EditResult AlreadyExists(RootedPath target) =>
        FileStore.Fail(EditStatus.AlreadyExists, $"'{target.RelativePath}' already exists.", target);

    private static EditResult Invalid(string message, string path) =>
        new(EditStatus.InvalidEdit, message) { Path = path };

    private static string Lines(int count) => count == 1 ? "1 line" : $"{count} lines";

    private enum ChangeKind { Create, Modify, Delete }

    /// <summary>A change that is ready to write.</summary>
    /// <param name="Target">The file.</param>
    /// <param name="Kind">Whether the file is created, modified or deleted.</param>
    /// <param name="File">The file as loaded, or null when creating it.</param>
    /// <param name="Bytes">The new file contents (empty for a delete).</param>
    /// <param name="NewHash">The hash of <paramref name="Bytes"/>; null for a delete.</param>
    /// <param name="Preview">The result to show BeforeWrite, and to return (with the new hash) once written.</param>
    private sealed record PendingWrite(RootedPath Target, ChangeKind Kind, LoadedFile? File, byte[] Bytes, string? NewHash, EditResult Preview);

    private union PrepareOutcome(PendingWrite, EditResult);
}
