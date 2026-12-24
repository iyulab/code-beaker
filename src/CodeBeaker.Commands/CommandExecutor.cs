using System.Diagnostics;
using System.Globalization;
using System.Text;
using CodeBeaker.Commands.Interfaces;
using CodeBeaker.Commands.Models;
using CodeBeaker.Commands.Utilities;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace CodeBeaker.Commands;

/// <summary>
/// Command executor with Docker API integration (bypassing shell)
/// </summary>
public sealed class CommandExecutor : ICommandExecutor
{
    private readonly IDockerClient _docker;
    private readonly IContainerExecStreamIO _streamIO;

    public CommandExecutor(IDockerClient docker, IContainerExecStreamIO? streamIO = null)
    {
        _docker = docker;
        _streamIO = streamIO ?? new DockerContainerExecStreamIO();
    }

    /// <summary>
    /// Execute command with pattern matching dispatch
    /// </summary>
    public async Task<CommandResult> ExecuteAsync(
        Command command,
        string containerId,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();

        try
        {
            var result = command switch
            {
                WriteFileCommand write => await ExecuteWriteFileAsync(write, containerId, cancellationToken),
                ReadFileCommand read => await ExecuteReadFileAsync(read, containerId, cancellationToken),
                CreateDirectoryCommand mkdir => await ExecuteCreateDirectoryAsync(mkdir, containerId, cancellationToken),
                CopyFileCommand copy => await ExecuteCopyFileAsync(copy, containerId, cancellationToken),
                ExecuteShellCommand shell => await ExecuteShellAsync(shell, containerId, cancellationToken),
                ListFilesCommand listFiles => await ExecuteListFilesAsync(listFiles, containerId, cancellationToken),
                DiffCommand diff => await TextEdits.DiffAsync(
                    diff, read => ExecuteReadFileAsync(read, containerId, cancellationToken)),
                ApplyPatchCommand applyPatch => await TextEdits.ApplyPatchAsync(
                    applyPatch,
                    read => ExecuteReadFileAsync(read, containerId, cancellationToken),
                    write => ExecuteWriteFileAsync(write, containerId, cancellationToken)),
                _ => throw new NotSupportedException($"Command type {command.Type} not supported")
            };

            result.Id = command.Id;
            result.DurationMs = (int)sw.ElapsedMilliseconds;
            return result;
        }
        catch (Exception ex)
        {
            return CommandResult.Fail(ex.Message, (int)sw.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// Execute commands in batch (sequential)
    /// </summary>
    public async Task<List<CommandResult>> ExecuteBatchAsync(
        IEnumerable<Command> commands,
        string containerId,
        CancellationToken cancellationToken = default)
    {
        var results = new List<CommandResult>();

        foreach (var command in commands)
        {
            var result = await ExecuteAsync(command, containerId, cancellationToken);
            results.Add(result);

            // Stop on first failure
            if (!result.Success)
            {
                break;
            }
        }

        return results;
    }

    public async Task<CommandResult> ImportArchiveAsync(
        Stream archive,
        string destination,
        string containerId,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();

        // head ends the archive by its length, for the same reason dd counts in write_file. -o: the
        // files belong to whoever unpacks them, not to the ids of the machine that packed them.
        var length = (archive.Length - archive.Position).ToString(CultureInfo.InvariantCulture);
        var tar = await RunExecAsync(
            containerId,
            ["sh", "-c", "mkdir -p -- \"$1\" && head -c \"$2\" | tar -x -o -f - -C \"$1\"", "import", destination, length],
            cancellationToken,
            stdin: archive);

        var result = tar.ExitCode == 0
            ? CommandResult.Ok(new { path = destination })
            : Failure("import the archive", tar);
        result.DurationMs = (int)sw.ElapsedMilliseconds;
        return result;
    }

    /// <summary>
    /// Write file using Docker Exec (bypasses shell)
    /// </summary>
    private async Task<CommandResult> ExecuteWriteFileAsync(
        WriteFileCommand command,
        string containerId,
        CancellationToken cancellationToken)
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

        try
        {
            // Missing parent directories are created, as the in-process runtimes do.
            var slash = command.Path.LastIndexOf('/');
            if (slash > 0)
            {
                var mkdir = await RunExecAsync(containerId, ["mkdir", "-p", "--", command.Path[..slash]], cancellationToken);
                if (mkdir.ExitCode != 0)
                {
                    return Failure("write file", mkdir);
                }
            }

            // dd rather than tee: tee echoes everything it writes to its stdout, and a write larger
            // than the pipe buffer stalls once nobody reads that. dd writes only the file, and of=
            // is an operand, so a path beginning with "-" is still taken as a path.
            // dd reads exactly the content's length and exits rather than waiting for the end of
            // its input: an exec's stdin closed right after it starts does not reliably reach the
            // process as end-of-file, and a writer waiting for it never finishes.
            var args = new List<string>
            {
                "dd", $"of={command.Path}", "bs=64K", "status=none",
                "iflag=fullblock,count_bytes", $"count={bytes.Length.ToString(CultureInfo.InvariantCulture)}"
            };
            if (command.Mode == FileWriteMode.Append)
            {
                args.AddRange(["oflag=append", "conv=notrunc"]);
            }

            var write = await RunExecAsync(containerId, [.. args], cancellationToken, stdin: new MemoryStream(bytes));
            return write.ExitCode == 0
                ? CommandResult.Ok(new WriteFileOutput(command.Path, bytes.Length))
                : Failure("write file", write);
        }
        catch (Exception ex)
        {
            return CommandResult.Fail($"Failed to write file: {ex.Message}");
        }
    }

    /// <summary>
    /// Read file using Docker Exec
    /// </summary>
    private async Task<CommandResult> ExecuteReadFileAsync(
        ReadFileCommand command,
        string containerId,
        CancellationToken cancellationToken)
    {
        try
        {
            var read = await RunExecAsync(containerId, ["cat", "--", command.Path], cancellationToken);
            return read.ExitCode == 0
                ? CommandResult.Ok(new ReadFileOutput(command.Path, read.Stdout))
                : Failure("read file", read);
        }
        catch (Exception ex)
        {
            return CommandResult.Fail($"Failed to read file: {ex.Message}");
        }
    }

    /// <summary>
    /// Create directory using Docker Exec
    /// </summary>
    private async Task<CommandResult> ExecuteCreateDirectoryAsync(
        CreateDirectoryCommand command,
        string containerId,
        CancellationToken cancellationToken)
    {
        string[] args = command.Recursive
            ? ["mkdir", "-p", "--", command.Path]
            : ["mkdir", "--", command.Path];

        var mkdir = await RunExecAsync(containerId, args, cancellationToken);
        return mkdir.ExitCode == 0
            ? CommandResult.Ok(new { path = command.Path })
            : Failure("create directory", mkdir);
    }

    /// <summary>
    /// Copy file using Docker Exec
    /// </summary>
    private async Task<CommandResult> ExecuteCopyFileAsync(
        CopyFileCommand command,
        string containerId,
        CancellationToken cancellationToken)
    {
        string[] args = command.Overwrite
            ? ["cp", "-f", "--", command.Source, command.Destination]
            : ["cp", "-n", "--", command.Source, command.Destination];

        var copy = await RunExecAsync(containerId, args, cancellationToken);
        return copy.ExitCode == 0
            ? CommandResult.Ok(new { source = command.Source, destination = command.Destination })
            : Failure("copy file", copy);
    }

    /// <summary>
    /// Execute shell command directly (optimized path, no shell wrapper)
    /// </summary>
    private async Task<CommandResult> ExecuteShellAsync(
        ExecuteShellCommand command,
        string containerId,
        CancellationToken cancellationToken)
    {
        var shell = await RunExecAsync(
            containerId,
            [command.CommandName, .. command.Args],
            cancellationToken,
            workingDirectory: command.WorkingDirectory,
            environment: command.Environment?.Select(kv => $"{kv.Key}={kv.Value}").ToList());

        return CommandResult.FromShellOutput(
            new ShellCommandOutput((int)shell.ExitCode, shell.Stdout, shell.Stderr));
    }

    /// <summary>
    /// Runs one process in the container and waits for it to exit. With <paramref name="stdin"/>,
    /// that content is written to the process and its stdin closed before the output is read.
    /// </summary>
    private async Task<ExecOutcome> RunExecAsync(
        string containerId,
        string[] cmd,
        CancellationToken cancellationToken,
        Stream? stdin = null,
        string? workingDirectory = null,
        IList<string>? environment = null)
    {
        var execConfig = new ContainerExecCreateParameters
        {
            Cmd = cmd,
            AttachStdin = stdin is not null,
            AttachStdout = true,
            AttachStderr = true,
            WorkingDir = workingDirectory ?? "/workspace",
            Env = environment ?? []
        };

        var execResponse = await _docker.Exec.CreateContainerExecAsync(containerId, execConfig, cancellationToken);
        using var stream = await _docker.Exec.StartContainerExecAsync(execResponse.ID, new ContainerExecStartParameters { TTY = false }, cancellationToken);

        // Read while writing: a process that prints before it has read everything would otherwise
        // wait for a reader, and one that gives up early leaves nobody to write to.
        using var finished = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var writing = stdin is null ? Task.CompletedTask : _streamIO.WriteInputAsync(stream, stdin, finished.Token);
        var output = await ReadStreamAsync(stream, cancellationToken);
        await finished.CancelAsync();
        try
        {
            await writing;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            // The process is over; whether it needed the rest is told by its exit code.
        }

        // The exec has finished once its output stream closes; the daemon holds the exit code.
        // A missing exit code means the daemon does not consider the exec finished; reporting
        // that as any particular exit code would turn "unknown" into success or failure.
        var inspect = await _docker.Exec.InspectContainerExecAsync(execResponse.ID, cancellationToken);
        var exitCode = inspect.ExitCode
            ?? throw new InvalidOperationException("The Docker daemon reported no exit code for the finished command");

        return new ExecOutcome(exitCode, output.Stdout, output.Stderr);
    }

    private static CommandResult Failure(string action, ExecOutcome outcome) =>
        CommandResult.Fail(outcome.Stderr.Trim() is { Length: > 0 } error
            ? $"Failed to {action}: {error}"
            : $"Failed to {action}: exited with code {outcome.ExitCode}");

    private sealed record ExecOutcome(long ExitCode, string Stdout, string Stderr);

    /// <summary>
    /// Read multiplexed Docker stream
    /// </summary>
    private Task<(string Stdout, string Stderr)> ReadStreamAsync(
        MultiplexedStream stream,
        CancellationToken cancellationToken)
        => _streamIO.ReadOutputAsync(stream, cancellationToken);

    /// <summary>
    /// Execute ListFilesCommand - Get file tree structure
    /// Phase 14: Runtime Handlers
    /// </summary>
    private async Task<CommandResult> ExecuteListFilesAsync(
        ListFilesCommand command,
        string containerId,
        CancellationToken cancellationToken)
    {
        try
        {
            var find = await RunExecAsync(containerId, [.. BuildFindArgs(command)], cancellationToken);
            if (find.ExitCode != 0)
            {
                return Failure("list files", find);
            }

            return CommandResult.Ok(new ListFilesOutput(ParseFindOutput(find.Stdout, command.Path)));
        }
        catch (Exception ex)
        {
            return CommandResult.Fail($"Failed to list files: {ex.Message}");
        }
    }

    /// <summary>
    /// Build the find argv with filters.
    /// Every element becomes a separate Docker exec argument, so a value interpolated
    /// here (path, pattern) cannot be reinterpreted as shell syntax.
    /// </summary>
    private static IList<string> BuildFindArgs(ListFilesCommand command)
    {
        var args = new List<string> { "find", command.Path };

        // Add max depth
        if (!command.Recursive)
        {
            args.Add("-maxdepth");
            args.Add("1");
        }
        else if (command.MaxDepth > 0)
        {
            args.Add("-maxdepth");
            args.Add(command.MaxDepth.ToString(CultureInfo.InvariantCulture));
        }

        // Exclude hidden files
        if (!command.IncludeHidden)
        {
            args.Add("-not");
            args.Add("-path");
            args.Add("*/.*");
        }

        // Add pattern filter
        if (!string.IsNullOrEmpty(command.Pattern))
        {
            args.Add("-name");
            args.Add(command.Pattern);
        }

        // Each entry as type|size|mtime|path. stat prints it rather than find's own -printf, which
        // only GNU find has: an Alpine image's find refuses it.
        args.AddRange(["-exec", "stat", "-c", "%F|%s|%Y|%n", "{}", "+"]);

        return args;
    }

    /// <summary>
    /// Reads the lines <see cref="BuildFindArgs"/> asked for into the tree the command returns.
    /// </summary>
    private static FileTreeNode ParseFindOutput(string output, string rootPath) => FileTree.Build(
        rootPath,
        from line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        // The path is the last field and may itself contain '|'.
        let parts = line.Split('|', 4)
        where parts.Length == 4
        select new FileTree.Entry(
            parts[3],
            IsDirectory: parts[0] == "directory",
            long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) ? size : 0,
            DateTimeOffset.FromUnixTimeSeconds(
                long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mtime) ? mtime : 0).UtcDateTime));
}
