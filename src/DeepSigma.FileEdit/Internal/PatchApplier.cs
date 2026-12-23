using System.Diagnostics;

namespace DeepSigma.FileEdit.Internal;

/// <summary>
/// Applies a multi-file patch: parses it, resolves and checks every path, turns each file into an
/// <see cref="EditRequest"/> for the shared <see cref="EditPipeline"/>, and describes the outcome for the whole patch.
/// </summary>
internal static class PatchApplier
{
    public static async Task<EditResult> ApplyAsync(EditPipeline pipeline, string root, string patch, EditOptions options, CancellationToken ct)
    {
        if (options.ExpectedHash is not null)
            return new EditResult(EditStatus.InvalidEdit,
                "ExpectedHash is not supported for patches, which can touch several files; their context lines guard against stale content.");
        if (!PatchParser.TryParse(patch, out var filePatches, out var parseError))
            return new EditResult(EditStatus.InvalidEdit, $"Malformed patch: {parseError}");

        // Resolve and check every path before touching any file.
        var requests = new EditRequest[filePatches.Count];
        var problems = new EditResult?[filePatches.Count];
        HashSet<string> seen = [with(PathLocks.Comparer)];
        for (int i = 0; i < filePatches.Count; i++)
        {
            var file = filePatches[i];
            if (file.OldPath is null && file.NewPath is null)
                problems[i] = new EditResult(EditStatus.InvalidEdit, $"Invalid patch: line {file.LineNumber} has /dev/null on both sides.");
            else if (file.OldPath is not null && file.NewPath is not null && file.OldPath != file.NewPath)
                problems[i] = EditResult.InvalidPath($"Renames are not supported ('{file.OldPath}' -> '{file.NewPath}').", file.NewPath);
            else if (!RootedPath.TryResolve(root, file.Path, out var target, out var pathError))
                problems[i] = EditResult.InvalidPath(pathError, file.Path);
            else if (!seen.Add(target.FullPath))
                problems[i] = EditResult.Invalid($"'{target.RelativePath}' appears more than once in the patch.", target);
            else
                requests[i] = ToRequest(target, file);
        }
        if (problems.Any(p => p is not null))
            return NotApplied([.. problems.Select((p, i) => p ?? new EditResult(EditStatus.Skipped,
                $"'{filePatches[i].Path}' was not written because another file in the patch failed validation.") { Path = filePatches[i].Path })],
                "failed validation");

        bool needDiff = options.DryRun || options.BeforeWrite is not null;
        var batch = await pipeline.RunAsync(requests, options,
            previews => Combined(EditStatus.Success, $"The patch is ready to change {Messages.Plural(previews.Length, "file")}.", previews, withDiff: true), ct)
            .ConfigureAwait(false);
        var files = batch.Files;

        return batch.Stage switch
        {
            BatchStage.Failed => NotApplied(files, "failed validation"),
            BatchStage.Stale => NotApplied(files, "changed while BeforeWrite was running"),
            BatchStage.DryRun => Combined(EditStatus.Success, $"Dry run, nothing written. The patch would change {Messages.Plural(files.Length, "file")}.", files, withDiff: true),
            BatchStage.Rejected => Combined(EditStatus.Rejected, "BeforeWrite rejected the patch; nothing was written.", files, withDiff: true),
            BatchStage.Written => Combined(EditStatus.Success, $"Applied the patch to {Messages.Plural(files.Length, "file")}.", files, needDiff),
            BatchStage.PartlyWritten => PartlyWritten(files, needDiff),
            _ => throw new UnreachableException($"Unknown batch stage {batch.Stage}."),
        };
    }

    private static EditRequest ToRequest(RootedPath target, FilePatch file) =>
        file.OldPath is null ? new(target, ChangeKind.Create, (t, _) => PatchPlanner.PlanCreate(t, file))
        : file.NewPath is null ? new(target, ChangeKind.Delete, (t, document) => PatchPlanner.PlanDelete(t, document, file))
        : new(target, ChangeKind.Modify, (t, document) => PatchPlanner.PlanModify(t, document, file));

    /// <summary>Some files failed a check, so nothing was written; the rest are Skipped.</summary>
    private static EditResult NotApplied(EditResult[] files, string reason)
    {
        var failures = files.Where(f => f.Status != EditStatus.Skipped).ToArray();
        return Combined(failures[0].Status,
            $"The patch was not applied: {failures.Length} of {Messages.Plural(files.Length, "file")} {reason}; nothing was written. {failures[0].Message}",
            files, withDiff: false);
    }

    private static EditResult PartlyWritten(EditResult[] files, bool withDiff)
    {
        int failedAt = Array.FindIndex(files, f => !f.Succeeded);
        var failure = files[failedAt];
        int written = files.Take(failedAt).Count(f => f.Succeeded);
        return Combined(failure.Status,
            $"The patch was partly applied: {Messages.Plural(written, "file")} written, then {failure.Message} {Messages.Plural(files.Length - failedAt - 1, "file")} not attempted.",
            files, withDiff);
    }

    private static EditResult Combined(EditStatus status, string message, EditResult[] files, bool withDiff) =>
        new(status, message, Hash: null, withDiff ? string.Concat(files.Select(f => f.Diff)) : null) { Files = files };

}
