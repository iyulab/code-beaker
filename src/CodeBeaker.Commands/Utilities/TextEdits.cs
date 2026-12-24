using CodeBeaker.Commands.Models;

namespace CodeBeaker.Commands.Utilities;

/// <summary>
/// <see cref="DiffCommand"/> and <see cref="ApplyPatchCommand"/> over whatever reads and writes a
/// runtime's files. The work is done on text in this process, so it is the same for a container
/// and for the host; only getting at the files differs.
/// </summary>
public static class TextEdits
{
    public static async Task<CommandResult> DiffAsync(
        DiffCommand command,
        Func<ReadFileCommand, Task<CommandResult>> readFile)
    {
        var (original, originalError) = await SideAsync(command.OriginalPath, command.OriginalContent, "original", "Original", readFile);
        if (originalError is not null)
        {
            return CommandResult.Fail(originalError);
        }

        var (modified, modifiedError) = await SideAsync(command.ModifiedPath, command.ModifiedContent, "modified", "Modified", readFile);
        if (modifiedError is not null)
        {
            return CommandResult.Fail(modifiedError);
        }

        var diff = DiffGenerator.GenerateUnifiedDiff(
            original,
            modified,
            command.OriginalPath ?? "original",
            command.ModifiedPath ?? "modified",
            command.ContextLines);
        var stats = DiffGenerator.CalculateStats(original, modified);

        return CommandResult.Ok(new DiffResult
        {
            Diff = diff,
            AddedLines = stats.added,
            RemovedLines = stats.removed,
            ModifiedLines = stats.modified,
            Identical = string.IsNullOrEmpty(diff)
        });
    }

    private static async Task<(string Content, string? Error)> SideAsync(
        string? path, string? content, string side, string property, Func<ReadFileCommand, Task<CommandResult>> readFile)
    {
        if (!string.IsNullOrEmpty(path))
        {
            var read = await readFile(new ReadFileCommand { Path = path });
            return read is { Success: true, Result: ReadFileOutput file }
                ? (file.Content, null)
                : (string.Empty, $"Failed to read {side} file: {read.Error}");
        }

        return content is not null
            ? (content, null)
            : (string.Empty, $"Either {property}Path or {property}Content must be provided");
    }

    public static async Task<CommandResult> ApplyPatchAsync(
        ApplyPatchCommand command,
        Func<ReadFileCommand, Task<CommandResult>> readFile,
        Func<WriteFileCommand, Task<CommandResult>> writeFile)
    {
        if (PatchTarget(command) is not { } targetPath)
        {
            return CommandResult.Fail("No valid patches found in diff");
        }

        var read = await readFile(new ReadFileCommand { Path = targetPath });
        if (read is not { Success: true, Result: ReadFileOutput original })
        {
            return CommandResult.Fail($"Target file not found: {targetPath}");
        }

        var patched = PatchApplicator.ApplyPatch(command.Patch, original.Content, command.DryRun);
        if (!patched.Success)
        {
            // A patch that does not apply is a failed command, as a shell command's non-zero exit
            // is; the patch result still travels with it so the caller can see which hunks failed.
            return new CommandResult
            {
                Success = false,
                Result = patched,
                Error = patched.Errors.Count > 0
                    ? $"Failed to apply patch: {string.Join("; ", patched.Errors)}"
                    : $"Failed to apply patch: {patched.HunksFailed} hunk(s) did not apply"
            };
        }

        // Empty is a result like any other: a patch may remove every line.
        if (!command.DryRun && patched.ModifiedContent is { } content)
        {
            var write = await writeFile(new WriteFileCommand { Path = targetPath, Content = content });
            if (!write.Success)
            {
                return CommandResult.Fail($"Failed to write patched file: {write.Error}");
            }
        }

        return CommandResult.Ok(patched);
    }

    /// <summary>
    /// The file a patch changes: the command's own target, or the one the patch's header names.
    /// <see langword="null"/> when there is neither.
    /// </summary>
    public static string? PatchTarget(ApplyPatchCommand command)
    {
        if (!string.IsNullOrEmpty(command.TargetPath))
        {
            return command.TargetPath;
        }

        var patches = PatchApplicator.ParseUnifiedDiff(command.Patch);
        if (patches.Count == 0)
        {
            return null;
        }

        var fileName = patches[0].ModifiedFile;
        return command.Strip > 0
            ? string.Join('/', fileName.Split('/', '\\').Skip(command.Strip))
            : fileName;
    }
}
