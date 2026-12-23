namespace DeepSigma.FileEdit.Internal;

/// <summary>Reads a whole file, or a range of its lines, decoded and numbered exactly as edits see it.</summary>
internal static class RangeReader
{
    public static async Task<EditResult> ReadAsync(RootedPath target, int? startLine, int? endLine, long maxFileBytes, CancellationToken ct)
    {
        if (startLine < 1)
            return EditResult.Invalid($"startLine must be 1 or more, not {startLine}.", target);
        if (endLine < (startLine ?? 1))
            return EditResult.Invalid($"endLine ({endLine}) is before startLine ({startLine ?? 1}).", target);

        using (await PathLocks.AcquireAsync(target.FullPath, ct).ConfigureAwait(false))
        {
            if (!(await FileStore.LoadAsync(target, maxFileBytes, ct).ConfigureAwait(false)).TryGet(out var file, out var failure))
                return failure;
            return Slice(target, file, startLine, endLine);
        }
    }

    private static EditResult Slice(RootedPath target, LoadedFile file, int? startLine, int? endLine)
    {
        var document = file.Document;
        int total = document.Lines.Count;

        if (startLine is null && endLine is null)
            return Read(document.Text, $"Read {Messages.Plural(total, "line")}.");

        int start = startLine ?? 1;
        if (start > Math.Max(total, 1))
            return EditResult.Invalid($"startLine {start} is past the end of '{target.RelativePath}', which has {Messages.Plural(total, "line")}.", target);
        if (total == 0)
            return Read("", "Read 0 lines; the file is empty.");

        int end = Math.Min(endLine ?? total, total);
        return Read(document.Text[document.Lines.Start(start)..document.Lines.End(end)], $"Read lines {start}-{end} of {total}.");

        EditResult Read(string content, string message) =>
            new(EditStatus.Success, message, file.Hash) { Path = target.RelativePath, Content = content, TotalLines = total };
    }

}
