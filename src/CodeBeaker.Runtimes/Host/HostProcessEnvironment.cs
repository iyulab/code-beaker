using System.Diagnostics;
using CodeBeaker.Commands.Models;
using CodeBeaker.Commands.Utilities;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Monitoring;

namespace CodeBeaker.Runtimes.Host;

/// <summary>
/// A session whose commands run as processes of this host, in a workspace directory of its own.
/// Everything that does not depend on the language is here — files, shell commands, limits, usage —
/// so a runtime says only how its language runs code and installs packages.
/// </summary>
internal abstract class HostProcessEnvironment(RuntimeConfig config, RuntimeType type) : IExecutionEnvironment, IResourceMonitor
{
    private readonly ResourceUsageHistory _usageHistory = new();
    private readonly HostFiles _files = new(config.WorkspaceDirectory);
    private Process? _currentProcess;

    protected RuntimeConfig Config { get; } = config;

    public string EnvironmentId { get; } = Guid.NewGuid().ToString("N")[..12];
    public RuntimeType RuntimeType { get; } = type;
    public EnvironmentState State { get; private set; } = EnvironmentState.Ready;
    public abstract IReadOnlyList<string> SupportedCommands { get; }

    /// <summary>
    /// Directories searched for a program before the host's own <c>PATH</c>, and put in front of it
    /// for the program itself — where this runtime's toolchain is.
    /// </summary>
    protected virtual IEnumerable<string> ToolDirectories => [];

    /// <summary>Variables this runtime's toolchain needs; the session's own win over them.</summary>
    protected virtual IReadOnlyDictionary<string, string> ToolVariables => new Dictionary<string, string>();

    /// <summary>The file extension and command that run code in <paramref name="language"/>, or
    /// <see langword="null"/> when this runtime cannot.</summary>
    protected abstract CodeLaunch? LaunchFor(string language);

    /// <summary>The command that installs packages.</summary>
    protected virtual (string Program, IReadOnlyList<string> Arguments) InstallCommand(InstallPackagesCommand command) =>
        throw new NotSupportedException();

    public async Task<CommandResult> ExecuteAsync(Command command, CancellationToken cancellationToken = default)
    {
        if (State == EnvironmentState.Stopped)
        {
            throw new InvalidOperationException("Environment is stopped");
        }

        if (!SupportedCommands.Contains(command.Type))
        {
            return CommandTypes.Unsupported(command, RuntimeType.ToString(), SupportedCommands);
        }

        State = EnvironmentState.Running;
        var stopwatch = Stopwatch.StartNew();

        CommandResult result;
        try
        {
            result = command switch
            {
                ExecuteShellCommand shell => await RunAsync(shell, null, cancellationToken),
                ExecuteCodeCommand code => await RunCodeAsync(code, cancellationToken),
                InstallPackagesCommand install => await InstallAsync(install, cancellationToken),
                WriteFileCommand write => await _files.WriteAsync(write, cancellationToken),
                ReadFileCommand read => await _files.ReadAsync(read, cancellationToken),
                CreateDirectoryCommand create => await _files.CreateDirectoryAsync(create),
                CopyFileCommand copy => await _files.CopyAsync(copy),
                ListFilesCommand list => await _files.ListAsync(list),
                DiffCommand diff => await TextEdits.DiffAsync(diff, read => _files.ReadAsync(read, cancellationToken)),
                ApplyPatchCommand patch => await TextEdits.ApplyPatchAsync(
                    patch, read => _files.ReadAsync(read, cancellationToken), write => _files.WriteAsync(write, cancellationToken)),
                _ => throw new NotSupportedException($"The '{command.Type}' command is declared as supported but not handled"),
            };
            State = EnvironmentState.Idle;
        }
        catch (Exception ex)
        {
            State = EnvironmentState.Error;
            result = CommandResult.Fail(ex.Message);
        }

        result.Id = command.Id;
        result.DurationMs = (int)stopwatch.ElapsedMilliseconds;
        return result;
    }

    public async Task<CommandResult> ImportArchiveAsync(Stream archive, string destination, CancellationToken cancellationToken = default)
    {
        if (State == EnvironmentState.Stopped)
        {
            throw new InvalidOperationException("Environment is stopped");
        }

        var stopwatch = Stopwatch.StartNew();
        var result = await _files.ImportAsync(archive, destination, cancellationToken);
        result.DurationMs = (int)stopwatch.ElapsedMilliseconds;
        return result;
    }

    private async Task<CommandResult> RunCodeAsync(ExecuteCodeCommand command, CancellationToken cancellationToken)
    {
        var language = string.IsNullOrWhiteSpace(command.Language) ? Config.Environment : command.Language;
        if (LaunchFor(language) is not { } launch)
        {
            return CommandResult.Fail($"The {RuntimeType} runtime does not run '{language}' code");
        }

        var file = Path.Combine(Path.GetFullPath(Config.WorkspaceDirectory), launch.NewFileName());
        await File.WriteAllTextAsync(file, command.Code, cancellationToken);
        try
        {
            return await RunAsync(
                new ExecuteShellCommand { CommandName = launch.Command[0], Args = [.. launch.Command.Skip(1), file] },
                command.Timeout,
                cancellationToken);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private Task<CommandResult> InstallAsync(InstallPackagesCommand command, CancellationToken cancellationToken)
    {
        var (program, arguments) = InstallCommand(command);
        return RunAsync(new ExecuteShellCommand { CommandName = program, Args = [.. arguments] }, null, cancellationToken);
    }

    private Task<CommandResult> RunAsync(ExecuteShellCommand command, int? timeoutSeconds, CancellationToken cancellationToken)
    {
        var directories = ToolDirectories.ToList();
        var environment = new Dictionary<string, string>(ToolVariables);
        if (directories.Count > 0)
        {
            environment["PATH"] = string.Join(
                Path.PathSeparator, [.. directories, Environment.GetEnvironmentVariable("PATH") ?? string.Empty]);
        }

        foreach (var (key, value) in Config.EnvironmentVariables.Concat(command.Environment ?? []))
        {
            environment[key] = value;
        }

        return ShellProcess.RunAsync(
            new ExecuteShellCommand
            {
                CommandName = FindTool(command.CommandName, directories),
                Args = command.Args,
                WorkingDirectory = _files.Resolve(command.WorkingDirectory ?? "."),
                Environment = environment,
            },
            Config.WorkspaceDirectory,
            timeoutSeconds ?? Config.ResourceLimits?.TimeoutSeconds ?? ShellProcess.DefaultTimeoutSeconds,
            process => _currentProcess = process,
            cancellationToken);
    }

    /// <summary>
    /// The program itself when it is in one of the directories: a process is looked up in this
    /// process's <c>PATH</c>, not in the one it is given.
    /// </summary>
    private static string FindTool(string program, IEnumerable<string> directories)
    {
        if (program.AsSpan().ContainsAny('/', '\\'))
        {
            return program;
        }

        string[] suffixes = OperatingSystem.IsWindows() ? [".exe", ".cmd", ""] : [""];
        return directories
            .SelectMany(directory => suffixes.Select(suffix => Path.Combine(directory, program + suffix)))
            .FirstOrDefault(File.Exists) ?? program;
    }

    public Task<EnvironmentState> GetStateAsync(CancellationToken cancellationToken = default) => Task.FromResult(State);

    public Task CleanupAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _currentProcess?.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // It finished on its own in the meantime.
        }

        _currentProcess = null;
        State = EnvironmentState.Stopped;
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await CleanupAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// What the command that is running now uses. Between commands there is no process and so
    /// nothing to measure.
    /// </summary>
    public Task<ResourceUsage> GetCurrentUsageAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (_currentProcess is { HasExited: false } process)
            {
                process.Refresh();
                var usage = new ResourceUsage
                {
                    Timestamp = DateTime.UtcNow,
                    MemoryUsageBytes = process.WorkingSet64,
                    MemoryPeakBytes = process.PeakWorkingSet64,
                    CpuUsageNanoseconds = process.TotalProcessorTime.Ticks * 100,
                    ProcessCount = 1
                };

                _usageHistory.Record(usage);
                return Task.FromResult(usage);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The process ended while it was being measured.
        }

        return Task.FromResult(new ResourceUsage());
    }

    /// <summary>Limits on a host process are not watched; only its time is bounded.</summary>
    public Task<ResourceViolation?> CheckViolationsAsync(ResourceLimits limits, CancellationToken cancellationToken = default) =>
        Task.FromResult<ResourceViolation?>(null);

    public Task<List<ResourceUsage>> GetUsageHistoryAsync(int count = 10, CancellationToken cancellationToken = default) =>
        Task.FromResult(_usageHistory.Recent(count));

    public async Task<ResourceUsage?> GetResourceUsageAsync(CancellationToken cancellationToken = default) =>
        await GetCurrentUsageAsync(cancellationToken) is { MemoryUsageBytes: > 0 } usage ? usage : null;
}
