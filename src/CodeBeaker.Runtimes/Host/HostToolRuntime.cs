using System.ComponentModel;
using System.Diagnostics;
using CodeBeaker.Core.Interfaces;

namespace CodeBeaker.Runtimes.Host;

/// <summary>
/// A runtime that needs one program installed on this host: finds it, checks that it runs, and
/// opens sessions with it.
/// </summary>
public abstract class HostToolRuntime : IExecutionRuntime
{
    private string? _toolPath;

    private protected HostToolRuntime()
    {
    }

    public abstract string Name { get; }
    public abstract RuntimeType Type { get; }
    public abstract string[] SupportedEnvironments { get; }
    public abstract RuntimeCapabilities GetCapabilities();

    /// <summary>The program's names in the order they are tried, without the Windows suffix.</summary>
    private protected abstract IReadOnlyList<string> ToolNames { get; }

    /// <summary>Where it is usually installed when <c>PATH</c> does not have it.</summary>
    private protected abstract IEnumerable<string> UsualLocations { get; }

    private protected abstract string InstallationPage { get; }

    private protected abstract Task<IExecutionEnvironment> OpenAsync(
        RuntimeConfig config, string toolPath, CancellationToken cancellationToken);

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) =>
        await FindToolAsync(cancellationToken) is not null;

    public async Task<IExecutionEnvironment> CreateEnvironmentAsync(
        RuntimeConfig config,
        CancellationToken cancellationToken = default)
    {
        var tool = await FindToolAsync(cancellationToken)
            ?? throw new InvalidOperationException(
                $"The {Name} runtime needs '{ToolNames[0]}', which is not installed or not in PATH. Install from: {InstallationPage}");

        Directory.CreateDirectory(config.WorkspaceDirectory);
        return await OpenAsync(config, tool, cancellationToken);
    }

    private async Task<string?> FindToolAsync(CancellationToken cancellationToken)
    {
        if (_toolPath is null && Locate() is { } path && await RunsAsync(path, cancellationToken))
        {
            _toolPath = path;
        }

        return _toolPath;
    }

    private string? Locate()
    {
        var suffix = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return ToolNames
            .SelectMany(name => directories.Select(directory => Path.Combine(directory, name + suffix)))
            .Concat(UsualLocations)
            .FirstOrDefault(File.Exists);
    }

    /// <summary>A file with the right name can still be a stub that installs nothing or asks to.</summary>
    private static async Task<bool> RunsAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(path, "--version")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            process.Start();
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private protected static string InHome(params string[] parts) =>
        Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), .. parts]);

    private protected static string InProgramFiles(params string[] parts) =>
        Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), .. parts]);

    private protected static string InLocalAppData(params string[] parts) =>
        Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), .. parts]);
}
