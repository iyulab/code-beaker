using System.Formats.Tar;
using System.IO.Enumeration;
using CodeBeaker.Commands.Models;
using CodeBeaker.Commands.Utilities;
using CodeBeaker.Core.Security;

namespace CodeBeaker.Runtimes.Host;

/// <summary>
/// The file commands over a workspace directory on this host, with the results the Docker runtime
/// gives for the same commands.
/// </summary>
internal sealed class HostFiles(string workspaceDirectory)
{
    public string Resolve(string path) => WorkspacePath.Resolve(path, workspaceDirectory);

    public async Task<CommandResult> WriteAsync(WriteFileCommand command, CancellationToken cancellationToken)
    {
        byte[] bytes;
        try
        {
            bytes = command.GetContentBytes();
        }
        catch (FormatException)
        {
            return CommandResult.Fail("Failed to write file: content is not valid base64");
        }

        return await TryAsync("write file", async () =>
        {
            var path = Resolve(command.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            await using var file = new FileStream(
                path, command.Mode == FileWriteMode.Append ? FileMode.Append : FileMode.Create, FileAccess.Write);
            await file.WriteAsync(bytes, cancellationToken);
            return new WriteFileOutput(command.Path, bytes.Length);
        });
    }

    /// <summary>An entry, or the target of a link, outside the destination makes it fail.</summary>
    public Task<CommandResult> ImportAsync(Stream archive, string destination, CancellationToken cancellationToken) =>
        TryAsync("import the archive", async () =>
        {
            var directory = Resolve(destination);
            Directory.CreateDirectory(directory);
            await TarFile.ExtractToDirectoryAsync(archive, directory, overwriteFiles: true, cancellationToken);
            return new { path = destination };
        });

    public Task<CommandResult> ReadAsync(ReadFileCommand command, CancellationToken cancellationToken) =>
        TryAsync("read file", async () =>
            new ReadFileOutput(command.Path, await File.ReadAllTextAsync(Resolve(command.Path), cancellationToken)));

    public Task<CommandResult> CreateDirectoryAsync(CreateDirectoryCommand command) =>
        TryAsync("create directory", () =>
        {
            var path = Resolve(command.Path);
            if (!command.Recursive)
            {
                if (Path.Exists(path))
                {
                    throw new IOException($"{command.Path} already exists");
                }

                if (!Directory.Exists(Path.GetDirectoryName(path)))
                {
                    throw new DirectoryNotFoundException($"The directory {command.Path} would be in does not exist");
                }
            }

            Directory.CreateDirectory(path);
            return Task.FromResult<object>(new { path = command.Path });
        });

    public Task<CommandResult> CopyAsync(CopyFileCommand command) =>
        TryAsync("copy file", () =>
        {
            var source = Resolve(command.Source);
            var destination = Resolve(command.Destination);

            // Into a directory under its own name, and keeping an existing file is not a failure:
            // both as cp does.
            if (Directory.Exists(destination))
            {
                destination = Path.Combine(destination, Path.GetFileName(source));
            }

            if (command.Overwrite || !File.Exists(destination))
            {
                File.Copy(source, destination, command.Overwrite);
            }

            return Task.FromResult<object>(new { source = command.Source, destination = command.Destination });
        });

    public Task<CommandResult> ListAsync(ListFilesCommand command) =>
        TryAsync("list files", () =>
        {
            var root = new DirectoryInfo(Resolve(command.Path));
            if (!root.Exists)
            {
                throw new DirectoryNotFoundException($"{command.Path} is not a directory");
            }

            var depth = !command.Recursive ? 1 : command.MaxDepth > 0 ? command.MaxDepth : int.MaxValue;
            var entries = Below(root, command.Path.Length > 1 ? command.Path.TrimEnd('/') : command.Path, depth, command);
            return Task.FromResult<object>(new ListFilesOutput(FileTree.Build(command.Path, entries)));
        });

    private static IEnumerable<FileTree.Entry> Below(DirectoryInfo directory, string path, int depth, ListFilesCommand command)
    {
        foreach (var item in directory.EnumerateFileSystemInfos().OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            if (!command.IncludeHidden && item.Name.StartsWith('.'))
            {
                continue;
            }

            var itemPath = path == "/" ? $"/{item.Name}" : $"{path}/{item.Name}";

            // A link is listed as itself and not followed: it can lead back up or out.
            var subdirectory = item.LinkTarget is null ? item as DirectoryInfo : null;

            if (string.IsNullOrEmpty(command.Pattern)
                || FileSystemName.MatchesSimpleExpression(command.Pattern, item.Name, ignoreCase: false))
            {
                yield return new FileTree.Entry(
                    itemPath, subdirectory is not null, (item as FileInfo)?.Length ?? 0, item.LastWriteTimeUtc);
            }

            if (subdirectory is not null && depth > 1)
            {
                foreach (var entry in Below(subdirectory, itemPath, depth - 1, command))
                {
                    yield return entry;
                }
            }
        }
    }

    private static async Task<CommandResult> TryAsync<T>(string action, Func<Task<T>> work)
    {
        try
        {
            return CommandResult.Ok(await work());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException)
        {
            return CommandResult.Fail($"Failed to {action}: {ex.Message}");
        }
    }
}
