using DeepSigma.FileEdit.Internal;

namespace DeepSigma.FileEdit;

public sealed partial class FileEditor
{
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
    public async Task<EditResult> ApplyPatchAsync(string patch, EditOptions? options = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(patch);
        options ??= EditOptions.None;
        if (options.ExpectedHash is not null)
            return new EditResult(EditStatus.InvalidEdit,
                "ExpectedHash is not supported for patches, which can touch several files; their context lines guard against stale content.");
        if (!PatchParser.TryParse(patch, out var filePatches, out var parseError))
            return new EditResult(EditStatus.InvalidEdit, $"Malformed patch: {parseError}");

        // Resolve and check every path before touching any file.
        var targets = new RootedPath[filePatches.Count];
        var problems = new EditResult?[filePatches.Count];
        var seen = new HashSet<string>(PathLocks.Comparer);
        for (int i = 0; i < filePatches.Count; i++)
        {
            var file = filePatches[i];
            if (file.OldPath is null && file.NewPath is null)
                problems[i] = new EditResult(EditStatus.InvalidEdit, $"Invalid patch: line {file.LineNumber} has /dev/null on both sides.");
            else if (file.OldPath is not null && file.NewPath is not null && file.OldPath != file.NewPath)
                problems[i] = Invalid($"Renames are not supported ('{file.OldPath}' -> '{file.NewPath}').", file.NewPath);
            else if (!RootedPath.TryResolve(Root, file.Path, out targets[i], out var pathError))
                problems[i] = Invalid(pathError, file.Path);
            else if (!seen.Add(targets[i].FullPath))
                problems[i] = FileStore.Fail(EditStatus.InvalidEdit, $"'{targets[i].RelativePath}' appears more than once in the patch.", targets[i]);
        }
        if (problems.Any(p => p is not null))
            return NotApplied(problems, filePatches, "failed validation");

        bool needDiff = options.DryRun || options.BeforeWrite is not null;
        var prepared = new PrepareOutcome[filePatches.Count];
        using (await PathLocks.AcquireAllAsync(targets.Select(t => t.FullPath), ct).ConfigureAwait(false))
        {
            for (int i = 0; i < filePatches.Count; i++)
                prepared[i] = await PrepareAsync(targets[i], KindOf(filePatches[i]), PlannerFor(filePatches[i]), needDiff, expectedHash: null, ct)
                    .ConfigureAwait(false);

            if (prepared.Any(p => p is EditResult { Succeeded: false }))
                return NotApplied([.. prepared.Select(p => p is EditResult { Succeeded: false } failure ? failure : null)], filePatches, "failed validation");
            if (options.DryRun)
                return Combined(EditStatus.Success, $"Dry run, nothing written. The patch would change {Files(prepared.Length)}.",
                    [.. prepared.Select(p => p is PendingWrite w ? AsDryRun(w.Preview) : (EditResult)p.Value!)], withDiff: true);
            if (options.BeforeWrite is null)
                return await WriteAllAsync(prepared, needDiff).ConfigureAwait(false);
        }

        var preview = Combined(EditStatus.Success, $"The patch is ready to change {Files(prepared.Length)}.", [.. prepared.Select(PreviewOf)], withDiff: true);
        if (!await options.BeforeWrite(preview, ct).ConfigureAwait(false))
            return preview with
            {
                Status = EditStatus.Rejected,
                Message = "BeforeWrite rejected the patch; nothing was written.",
                Files = [.. preview.Files.Select(AsRejected)],
            };

        using (await PathLocks.AcquireAllAsync(targets.Select(t => t.FullPath), ct).ConfigureAwait(false))
        {
            var changed = new EditResult?[prepared.Length];
            for (int i = 0; i < prepared.Length; i++)
                if (prepared[i] is PendingWrite pending)
                    changed[i] = await RecheckAsync(pending, ct).ConfigureAwait(false);
            if (changed.Any(c => c is not null))
                return NotApplied(changed, filePatches, "changed while BeforeWrite was running");

            return await WriteAllAsync(prepared, needDiff).ConfigureAwait(false);
        }
    }

    /// <summary>Writes each prepared file in patch order, stopping at the first failure.</summary>
    private static async Task<EditResult> WriteAllAsync(PrepareOutcome[] prepared, bool withDiff)
    {
        var results = new EditResult[prepared.Length];
        int failedAt = -1;
        for (int i = 0; i < prepared.Length; i++)
        {
            if (prepared[i] is not PendingWrite pending)
                results[i] = (EditResult)prepared[i].Value!; // a file the patch leaves unchanged
            else if (failedAt >= 0)
                results[i] = Skip(pending.Preview, "was not written because writing an earlier file failed");
            else if (!(results[i] = await WriteAsync(pending).ConfigureAwait(false)).Succeeded)
                failedAt = i;
        }

        if (failedAt < 0)
            return Combined(EditStatus.Success, $"Applied the patch to {Files(results.Length)}.", results, withDiff);

        int written = results.Take(failedAt).Count(r => r.Succeeded);
        var failure = results[failedAt];
        return Combined(failure.Status,
            $"The patch was partly applied: {Files(written)} written, then {failure.Message} " +
            $"{Files(results.Length - failedAt - 1)} not attempted.", results, withDiff);
    }

    /// <summary>The result when some files failed a check: nothing was written, and the other files are Skipped.</summary>
    private static EditResult NotApplied(EditResult?[] failures, List<FilePatch> filePatches, string reason)
    {
        var results = new EditResult[failures.Length];
        for (int i = 0; i < failures.Length; i++)
            results[i] = failures[i] ?? new EditResult(EditStatus.Skipped,
                $"'{filePatches[i].Path}' was not written because another file in the patch {reason}.") { Path = filePatches[i].Path };

        var first = failures.First(f => f is not null)!;
        int failed = failures.Count(f => f is not null);
        return Combined(first.Status, $"The patch was not applied: {failed} of {Files(failures.Length)} {reason}; nothing was written. {first.Message}",
            results, withDiff: false);
    }

    private static EditResult Combined(EditStatus status, string message, EditResult[] files, bool withDiff) =>
        new(status, message, Hash: null, withDiff ? string.Concat(files.Select(f => f.Diff)) : null) { Files = files };

    private static EditResult PreviewOf(PrepareOutcome outcome) =>
        outcome is PendingWrite pending ? pending.Preview : (EditResult)outcome.Value!;

    private static EditResult Skip(EditResult preview, string reason) =>
        preview with { Status = EditStatus.Skipped, Message = $"'{preview.Path}' {reason}." };

    private static ChangeKind KindOf(FilePatch file) =>
        file.OldPath is null ? ChangeKind.Create : file.NewPath is null ? ChangeKind.Delete : ChangeKind.Modify;

    private static Func<RootedPath, TextDocument, PlanOutcome> PlannerFor(FilePatch file) => KindOf(file) switch
    {
        ChangeKind.Create => (target, _) => PatchPlanner.PlanCreate(target, file),
        ChangeKind.Delete => (target, document) => PatchPlanner.PlanDelete(target, document, file),
        _ => (target, document) => PatchPlanner.PlanModify(target, document, file),
    };

    private static string Files(int count) => count == 1 ? "1 file" : $"{count} files";
}
