# DeepSigma.FileEdit

Safe, predictable text file edits from .NET: create, overwrite, exact replace, line edits and unified-diff patches. Every edit keeps the file's encoding, byte-order mark, line endings, final newline and Unix file mode, and goes through a temp file so a file is never left half-written. Expected failures (not found, ambiguous match, stale file, ...) come back as a status, not an exception, and a failed edit never changes the file. No dependencies.

Built for code that edits files on someone's behalf, including AI agents: results carry a short message meant to be shown to a person or a model, and every input can come straight from JSON.

## Install

```
dotnet add package DeepSigma.FileEdit
```

## Quick start

```csharp
using DeepSigma.FileEdit;

var editor = new FileEditor(@"C:\code\app");   // every path is resolved inside this root

var read = await editor.ReadAsync("src/Program.cs", startLine: 10, endLine: 20);
Console.WriteLine(read.Content);                // lines 10-20, exactly as the editor sees them

var result = await editor.ReplaceAsync("src/Program.cs", "int retries = 3;", "int retries = 5;",
    options: new() { ExpectedHash = read.Hash });     // fail as Stale if the file changed since the read

if (!result.Succeeded)
    Console.WriteLine($"{result.Status}: {result.Message}");
```

## Results

Every method returns an `EditResult`:

| Property | |
|---|---|
| `Status` | `Success`, or why nothing changed (below) |
| `Message` | A short explanation, e.g. *"The text to replace matches 3 times in 'a.cs', at lines 4, 19, 40. Include more surrounding text to make it unique, or set replaceAll."* |
| `Hash` | Lowercase hex SHA-256 of the whole file after the operation. Pass it as `ExpectedHash` on the next edit. |
| `Diff` | A unified diff of the change, produced only when needed (a dry run, or for `BeforeWrite`) |
| `Path` | The file, relative to the root, with `/` separators |
| `Content`, `TotalLines` | `ReadAsync` only |
| `Files` | `ApplyPatchAsync` only: one result per file |

| Status | Meaning |
|---|---|
| `NotFound` | The file does not exist |
| `AlreadyExists` | The file to create already exists |
| `NoMatch` | The text, patch context or expected lines were not found |
| `Ambiguous` | The text or patch context matched more than once; the message says where |
| `Stale` | The file changed since its hash was taken |
| `Rejected` | `BeforeWrite` said no |
| `InvalidEdit` | A bad path (including one outside the root), line range, overlapping edits or a malformed patch |
| `Unsupported` | The file is binary, or not valid UTF-8/16/32 |
| `TooLarge` | The file, or the edit's result, is over the size limit (10 MiB by default; `new FileEditor(root, maxFileBytes)`) |
| `IoError` | The file system refused, e.g. access denied or the file is in use |
| `Skipped` | Patches only: a valid file that was not written because another file failed |

Exceptions are only for programming errors (a null argument, a root that does not exist) and cancellation.

## Read

```csharp
var whole = await editor.ReadAsync("notes.md");
var range = await editor.ReadAsync("notes.md", startLine: 100, endLine: 150);   // an end past the last line is fine
Console.WriteLine($"{range.TotalLines} lines; hash {range.Hash}");
```

`Content` keeps the original line endings and has no line-number prefixes, so it can be copied straight into a `Replace` or `ExpectedText`. Line numbers are the same ones `EditLinesAsync` uses. `Hash` is always for the whole file, even for a range. Reading a file the editor will not edit (binary, too large, undecodable) fails the same way the edit would.

## Create and overwrite

```csharp
await editor.CreateAsync("docs/new.md", "# Title\n");      // AlreadyExists if it exists; parent folders are created
await editor.OverwriteAsync("docs/new.md", "# Better title\n");   // NotFound if it does not exist
```

New files are UTF-8 without a byte-order mark, written exactly as given. `OverwriteAsync` keeps the file's encoding, BOM and Unix mode, and converts the new text's line endings to the file's own.

## Replace

```csharp
await editor.ReplaceAsync("app.cs", "Connect(timeout: 30)", "Connect(timeout: 60)");
await editor.ReplaceAsync("app.cs", "OldName", "NewName", replaceAll: true);
```

- The match is exact, including whitespace and case. Only line endings are normalized: `"a\nb"` also matches `"a\r\nb"` in the file.
- The text must occur exactly once unless `replaceAll` is set; otherwise the result is `Ambiguous` with the match count and line numbers.
- The replacement's line endings are converted to the file's. Lines outside the match are untouched.

## Edit lines

A batch of inserts, replaces and deletes, applied in one read and one write. Line numbers are 1-based and inclusive, and **every number refers to the file before the batch**, so edits never shift each other.

```csharp
await editor.EditLinesAsync("app.cs",
[
    LineEdit.Insert(1, "using System.Text;"),                          // before line 1
    LineEdit.Replace(10, 12, "var x = 1;\nvar y = 2;", expectedText: "var x = 0;\nvar y = 0;\nvar z = 0;"),
    LineEdit.Delete(40, 41),
    LineEdit.Insert(101, "// end"),                                    // one past the last line appends
]);
```

- `Text` is whole lines; a trailing newline is optional, and `""` is one empty line (use `Delete` to remove lines).
- Edits may not overlap. An insert may sit just before or just after a replaced range, not inside it. Several inserts at the same line keep their order.
- `expectedText` (Replace and Delete) must match the lines' current text, apart from line endings. A mismatch returns `NoMatch` with the lines' actual text.
- If any edit is invalid or doesn't match, nothing in the batch is applied. Errors name the edit as `edits[i]`.
- New lines get the file's line ending; untouched lines keep theirs; a file without a final newline still has none.

From JSON, such as an agent's tool call, `LineEdit` deserializes directly:

```csharp
var json = """[{ "kind": "replace", "startLine": 10, "endLine": 12, "text": "...", "expectedText": "..." }]""";
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
var edits = JsonSerializer.Deserialize<List<LineEdit>>(json, options)!;
await editor.EditLinesAsync("app.cs", edits);
```

## Apply a patch

Applies a unified diff, as produced by `diff -u` or `git diff` (or by this library's own `Diff`), that can create, modify and delete several files.

```csharp
var result = await editor.ApplyPatchAsync(patchText);
foreach (var file in result.Files)
    Console.WriteLine($"{file.Status,-10} {file.Path}  {file.Message}");
```

- Each hunk's context and removed lines must match exactly, apart from line endings. A hunk applies at its stated line; if the file has shifted, it applies elsewhere only when those lines match at exactly one place (the message reports the offset). Otherwise the result is `NoMatch` or `Ambiguous`.
- **Every file is checked before any is written.** If one fails, nothing is written and the valid files are `Skipped`.
- Writes are not atomic across files: if writing one fails (say, access denied), the files before it stay written, the rest are not attempted, and `Files` reports each.
- A file is deleted only if the patch's removed lines are its whole content. New files are UTF-8 without a BOM.
- Paths must stay inside the root. git's `a/` and `b/` prefixes, timestamps, quoted paths and `\ No newline at end of file` are understood.
- Hunk line counts are enforced: a hunk with more or fewer lines than its header says is rejected rather than guessed at.
- Not supported: renames, copies, binary patches, and file modes from `new file mode` lines.

## Options

Every edit takes an optional `EditOptions`:

| Option | |
|---|---|
| `DryRun` | Check the edit and return its `Diff`, but write nothing |
| `ExpectedHash` | Return `Stale` unless the file still has this hash. Not for `CreateAsync` or `ApplyPatchAsync` (patch context guards against stale content instead). |
| `BeforeWrite` | `Func<EditResult, CancellationToken, Task<bool>>` called with the prepared change (its message, diff and the file's current hash) just before writing. Return `false` for `Rejected`. |

Review, then apply, with nothing able to change in between:

```csharp
var preview = await editor.EditLinesAsync("app.cs", edits, new() { DryRun = true });
Console.WriteLine(preview.Diff);

// preview.Hash is the file's current hash, so this fails as Stale if anything changed since the preview.
var applied = await editor.EditLinesAsync("app.cs", edits, new() { ExpectedHash = preview.Hash });
```

Or approve inside the edit:

```csharp
var result = await editor.ApplyPatchAsync(patchText, new()
{
    BeforeWrite = async (preview, ct) => await AskUserAsync(preview.Diff!, ct),
});
```

`BeforeWrite` runs without the file's lock held, so it may take as long as it needs. Afterwards the lock is taken again and the file rechecked: if it changed in the meantime, the edit returns `Stale` instead of writing. For a patch, `BeforeWrite` is called once with every file (`preview.Files`) and the combined diff, and every file is rechecked.

## Guarantees

- **Encoding.** UTF-8 (with or without a BOM), UTF-16 and UTF-32 (LE/BE, with a BOM) are read and written back the same way. Files that are not valid UTF-8 and have no BOM, or contain NUL characters, are `Unsupported` and never touched, so legacy-encoded and binary files are never corrupted.
- **Line endings.** Untouched lines keep their exact endings, including in files with mixed endings. New lines use the file's most common ending. A file without a final newline keeps it that way unless a patch says otherwise.
- **Atomic writes.** Each file is written to a temp file in the same folder, flushed to disk, then moved over the original. Readers see the old file or the new one, never a mix. The Unix file mode is kept.
- **Locking.** Operations on the same file are serialized within the process, across every `FileEditor` instance; different files proceed in parallel. Patches lock all their files in a fixed order, so overlapping patches cannot deadlock. To guard against other processes, use `ExpectedHash`.
- **Unchanged on failure.** Any status other than `Success` means the file was not modified (for patches, see the note on writes above). An edit that would leave the file identical is a `Success` that writes nothing.

## Using it with FileSearch

[DeepSigma.ProcessRunner.Tools.FileSearch](https://github.com/DeepSigma-LLC/Dotnet.DeepSigma.ProcessRunner) finds lines; FileEdit changes them. Use the search's working directory as the editor's root, and the matched line as the expected text, so the edit fails safely if the line changed after the search:

```csharp
using DeepSigma.Core.Monads;
using DeepSigma.FileEdit;
using DeepSigma.ProcessRunner.Tools.FileSearch;

var editor = new FileEditor(@"C:\code\app");
var found = await FileSearcher.Default.FindAsync(new SearchOptions("TODO") { WorkingDirectory = @"C:\code\app" });

if (found.TryGetValue(out var matches))
    foreach (var match in matches)
        await editor.EditLinesAsync(match.Path,
            [LineEdit.Replace(match.LineNumber, match.LineNumber, match.LineText.Replace("TODO", "DONE"), expectedText: match.LineText)]);
```

## Limits

- Files are processed in memory, up to `MaxFileBytes` (10 MiB by default), for reads and edits alike.
- Paths are checked lexically against the root; a symbolic link inside the root that points outside it is followed.
- Locking is per process. Use `ExpectedHash`, or `BeforeWrite`'s recheck, to detect changes made by other processes.
