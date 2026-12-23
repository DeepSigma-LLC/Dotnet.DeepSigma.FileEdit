using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace DeepSigma.FileEdit.Internal;

internal enum ChangeKind { Create, Modify, Delete }

/// <summary>One file's part of a batch: what to do to it, and how to plan the spans.</summary>
/// <param name="Target">The file.</param>
/// <param name="Kind">Create (the file must not exist), modify or delete (it must).</param>
/// <param name="Plan">Turns the file's current text into spans, or a failure. For a create, the text is empty.</param>
/// <param name="ExpectedHash">If set, the hash the file must still have.</param>
internal sealed record EditRequest(RootedPath Target, ChangeKind Kind, Func<RootedPath, TextDocument, Outcome<EditPlan>> Plan, string? ExpectedHash = null);

/// <summary>How far a batch got. Together with the per-file results, enough for a caller to describe the outcome.</summary>
internal enum BatchStage
{
    /// <summary>At least one file failed a check; nothing was written. The other files are Skipped.</summary>
    Failed,
    /// <summary>Everything checked out; nothing was written, as asked.</summary>
    DryRun,
    /// <summary>BeforeWrite declined; nothing was written.</summary>
    Rejected,
    /// <summary>At least one file changed while BeforeWrite ran; nothing was written. The other files are Skipped.</summary>
    Stale,
    /// <summary>Every file was written (or needed no change).</summary>
    Written,
    /// <summary>Writing one file failed: the files before it were written, the ones after it were not attempted.</summary>
    PartlyWritten,
}

/// <param name="Stage">How far the batch got.</param>
/// <param name="Files">One result per request, in order.</param>
internal sealed record BatchResult(BatchStage Stage, EditResult[] Files);

/// <summary>
/// The one edit pipeline, for a single file or a multi-file patch alike. Under every file's lock (taken in a fixed
/// order): prepare each change (load, check the expected hash, plan, apply the spans with the one shared function,
/// encode, diff if needed). If any file fails, nothing is written. Then return a dry run, or write, or release the
/// locks for BeforeWrite, retake them, recheck every file's hash, and write. Writes go through the one write path.
/// </summary>
internal sealed class EditPipeline(long maxFileBytes)
{
    public long MaxFileBytes { get; } = maxFileBytes;

    /// <param name="requests">The files and what to do to each. Paths must be distinct.</param>
    /// <param name="options">Dry run and BeforeWrite (ExpectedHash travels on each request).</param>
    /// <param name="describe">Builds what BeforeWrite is shown from the per-file previews.</param>
    /// <param name="ct">Cancels while checking; once writing starts, it finishes.</param>
    public async Task<BatchResult> RunAsync(IReadOnlyList<EditRequest> requests, EditOptions options,
        Func<EditResult[], EditResult> describe, CancellationToken ct)
    {
        bool needDiff = options.DryRun || options.BeforeWrite is not null;
        var prepared = new Outcome<PendingChange>[requests.Count];
        var paths = requests.Select(r => r.Target.FullPath).ToArray();

        using (await PathLocks.AcquireAllAsync(paths, ct).ConfigureAwait(false))
        {
            for (int i = 0; i < requests.Count; i++)
                prepared[i] = await PrepareAsync(requests[i], needDiff, ct).ConfigureAwait(false);

            if (prepared.Any(p => p is EditResult { Succeeded: false }))
                return OnlyFailures(BatchStage.Failed, [.. prepared.Select(p => p is EditResult { Succeeded: false } failure ? failure : null)],
                    requests, "failed validation");
            if (options.DryRun)
                return new(BatchStage.DryRun, [.. prepared.Select(p => p.TryGet(out var change, out var done) ? AsDryRun(change.Preview) : done)]);
            if (options.BeforeWrite is null || !prepared.Any(p => p is PendingChange))
                return await WriteAllAsync(prepared).ConfigureAwait(false);
        }

        EditResult[] previews = [.. prepared.Select(PreviewOf)];
        if (!await options.BeforeWrite(describe(previews), ct).ConfigureAwait(false))
            return new(BatchStage.Rejected, [.. prepared.Select(p => p.TryGet(out var change, out var done) ? AsRejected(change.Preview) : done)]);

        using (await PathLocks.AcquireAllAsync(paths, ct).ConfigureAwait(false))
        {
            var changed = new EditResult?[prepared.Length];
            for (int i = 0; i < prepared.Length; i++)
                if (prepared[i] is PendingChange change)
                    changed[i] = await RecheckAsync(change, ct).ConfigureAwait(false);
            if (changed.Any(c => c is not null))
                return OnlyFailures(BatchStage.Stale, changed, requests, "changed while BeforeWrite was running");

            return await WriteAllAsync(prepared).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Prepares one file's change without writing it. The caller holds the file's lock. Returns the change, or a
    /// result: a failure, or a success when the change would leave the file exactly as it is.
    /// </summary>
    private async Task<Outcome<PendingChange>> PrepareAsync(EditRequest request, bool needDiff, CancellationToken ct)
    {
        var target = request.Target;
        LoadedFile? file = null;
        TextDocument document;
        if (request.Kind == ChangeKind.Create)
        {
            if (File.Exists(target.FullPath) || Directory.Exists(target.FullPath))
                return EditResult.AlreadyExists(target);
            document = TextDocument.ForNewFile("");
        }
        else
        {
            if (!(await FileStore.LoadAsync(target, MaxFileBytes, ct).ConfigureAwait(false)).TryGet(out file, out var loadFailure))
                return loadFailure;
            document = file.Document;
            if (request.ExpectedHash is { } expected && !string.Equals(expected, file.Hash, StringComparison.OrdinalIgnoreCase))
                return EditResult.Stale(target, file.Hash, "since the expected hash was taken");
        }

        if (!request.Plan(target, document).TryGet(out var edit, out var planFailure))
            return planFailure;
        if (!Spans.TryApply(document.Text, edit.Spans, out string newText, out var sorted, out var spanError))
            return EditResult.Invalid(spanError, target);
        if (newText.Contains('\0')) // the original never has NUL (decoding rejects it), so the edit added it
            return EditResult.Invalid("The new text contains NUL characters; this library only writes text files.", target);

        string? Diff() => needDiff
            ? UnifiedDiff.Build(target.RelativePath, document.Lines, sorted, oldExists: file is not null, newExists: request.Kind != ChangeKind.Delete)
            : null;
        EditResult Preview() => new(EditStatus.Success, edit.Message, file?.Hash, Diff()) { Path = target.RelativePath };

        if (request.Kind == ChangeKind.Delete)
            return new DeleteFile(target, file!, Preview());

        if (!TryEncode(document, newText, target, out var bytes, out var encodeFailure))
            return encodeFailure;
        string newHash = FileStore.Hash(bytes);
        if (file is null)
            return new CreateFile(target, bytes, newHash, Preview());
        if (newHash == file.Hash)
            return new EditResult(EditStatus.Success, $"No changes; '{target.RelativePath}' was left untouched.", file.Hash, needDiff ? "" : null)
                { Path = target.RelativePath };
        return new ModifyFile(target, file, bytes, newHash, Preview());
    }

    /// <summary>
    /// After BeforeWrite ran without the lock: checks, under the lock again, that the file is as it was when the change
    /// was prepared. Returns the failure, or null if the write may go ahead.
    /// </summary>
    private static async Task<EditResult?> RecheckAsync(PendingChange change, CancellationToken ct)
    {
        var target = change.Target;
        string? current;
        try
        {
            current = await FileStore.HashIfExistsAsync(target, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex.IsIoError)
        {
            return EditResult.IoError(target, "recheck", ex);
        }

        if (current == change.OriginalHash)
            return null;
        if (change.OriginalHash is null)
            return EditResult.AlreadyExists(target);
        if (current is null)
            return EditResult.Fail(EditStatus.NotFound, $"'{target.RelativePath}' was deleted while BeforeWrite was running.", target);
        return EditResult.Stale(target, current, "while BeforeWrite was running");
    }

    /// <summary>Writes each prepared file in order, stopping at the first failure. The caller holds every lock.</summary>
    private static async Task<BatchResult> WriteAllAsync(Outcome<PendingChange>[] prepared)
    {
        var results = new EditResult[prepared.Length];
        bool failed = false;
        for (int i = 0; i < prepared.Length; i++)
        {
            if (!prepared[i].TryGet(out var change, out var done))
                results[i] = done; // a file the batch leaves unchanged
            else if (failed)
                results[i] = change.Preview with
                {
                    Status = EditStatus.Skipped,
                    Message = $"'{change.Target.RelativePath}' was not written because writing an earlier file failed.",
                };
            else
                failed = !(results[i] = await WriteAsync(change).ConfigureAwait(false)).Succeeded;
        }
        return new(failed ? BatchStage.PartlyWritten : BatchStage.Written, results);
    }

    /// <summary>
    /// The one write path: temp file then replace, or delete. Not cancellable: once a write starts it finishes, so a
    /// batch is never cut off between files without a report.
    /// </summary>
    private static async Task<EditResult> WriteAsync(PendingChange change)
    {
        var target = change.Target;
        try
        {
            return change switch
            {
                CreateFile create => await Written(create.Bytes, unixMode: null, createNew: true, create.NewHash).ConfigureAwait(false),
                ModifyFile modify => await Written(modify.Bytes, modify.File.UnixMode, createNew: false, modify.NewHash).ConfigureAwait(false),
                DeleteFile delete => Deleted(delete),
            };
        }
        catch (IOException) when (change is CreateFile && File.Exists(target.FullPath))
        {
            return EditResult.AlreadyExists(target); // created by another process after the check
        }
        catch (Exception ex) when (ex.IsIoError)
        {
            return EditResult.IoError(target, change is DeleteFile ? "delete" : "write", ex);
        }

        async Task<EditResult> Written(byte[] bytes, UnixFileMode? unixMode, bool createNew, string newHash)
        {
            await FileStore.WriteAsync(target, bytes, unixMode, createNew, CancellationToken.None).ConfigureAwait(false);
            return change.Preview with { Hash = newHash };
        }

        static EditResult Deleted(DeleteFile delete)
        {
            FileStore.Delete(delete.Target);
            return delete.Preview with { Hash = null };
        }
    }

    private bool TryEncode(TextDocument document, string text, RootedPath target, out byte[] bytes, [NotNullWhen(false)] out EditResult? failure)
    {
        try
        {
            bytes = document.Encode(text);
        }
        catch (EncoderFallbackException)
        {
            bytes = [];
            failure = EditResult.Invalid("The new text contains invalid Unicode (an unpaired surrogate).", target);
            return false;
        }

        failure = bytes.LongLength > MaxFileBytes ? EditResult.TooLarge(target, bytes.LongLength, MaxFileBytes) : null;
        return failure is null;
    }

    /// <summary>A result where some files failed: those failures, and Skipped for every other file.</summary>
    private static BatchResult OnlyFailures(BatchStage stage, EditResult?[] failures, IReadOnlyList<EditRequest> requests, string reason)
    {
        EditResult[] files = [.. failures.Select((failure, i) => failure ?? new EditResult(EditStatus.Skipped,
            $"'{requests[i].Target.RelativePath}' was not written because another file in the patch {reason}.") { Path = requests[i].Target.RelativePath })];
        return new(stage, files);
    }

    private static EditResult PreviewOf(Outcome<PendingChange> outcome) =>
        outcome.TryGet(out var change, out var done) ? change.Preview : done;

    private static EditResult AsDryRun(EditResult preview) =>
        preview with { Message = $"Dry run, nothing written. {preview.Message}" };

    private static EditResult AsRejected(EditResult preview) =>
        preview with { Status = EditStatus.Rejected, Message = "BeforeWrite rejected the change; nothing was written." };
}
