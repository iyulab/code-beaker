using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Security;
using CodeBeaker.Runtimes.Host;

namespace CodeBeaker.Runtimes.Deno;

/// <summary>
/// Deno 런타임 구현 (JavaScript/TypeScript 네이티브 지원)
/// </summary>
public sealed class DenoRuntime : HostToolRuntime
{
    public override string Name => "deno";
    public override RuntimeType Type => RuntimeType.Deno;
    public override string[] SupportedEnvironments => ["deno", "typescript", "javascript"];

    public override RuntimeCapabilities GetCapabilities() => new()
    {
        SupportedCommands = DenoEnvironment.Commands,
        StartupTimeMs = 80,
        MemoryOverheadMB = 30,
        Isolation = RuntimeIsolation.Permissions,
        SupportsFilesystemPersistence = true,
        SupportsNetworkAccess = true,
        MaxConcurrentExecutions = 100
    };

    private protected override IReadOnlyList<string> ToolNames => ["deno"];

    private protected override IEnumerable<string> UsualLocations => OperatingSystem.IsWindows()
        ? [InHome(".deno", "bin", "deno.exe"), InLocalAppData("deno", "deno.exe"), InProgramFiles("deno", "deno.exe"), @"C:\deno\deno.exe"]
        : [InHome(".deno", "bin", "deno"), "/opt/homebrew/bin/deno", "/usr/local/bin/deno"];

    private protected override string InstallationPage => "https://deno.com/";

    private protected override Task<IExecutionEnvironment> OpenAsync(
        RuntimeConfig config, string toolPath, CancellationToken cancellationToken) =>
        Task.FromResult<IExecutionEnvironment>(new DenoEnvironment(config, toolPath));
}

/// <summary>
/// Deno 실행 환경. <c>execute</c>의 코드는 세션의 권한만 갖고 돈다. 셸 명령은 적힌 그대로 돈다 —
/// <c>deno</c>를 부르면 권한은 그 명령의 인자가 정한다.
/// </summary>
internal sealed class DenoEnvironment(RuntimeConfig config, string denoPath)
    : HostProcessEnvironment(config, RuntimeType.Deno)
{
    public static IReadOnlyList<string> Commands { get; } = CommandTypes.AllExcept("start_service");

    public override IReadOnlyList<string> SupportedCommands => Commands;

    protected override IEnumerable<string> ToolDirectories => [Path.GetDirectoryName(denoPath)!];

    protected override IReadOnlyDictionary<string, string> ToolVariables => new Dictionary<string, string>
    {
        ["DENO_DIR"] = Path.Combine(Path.GetFullPath(Config.WorkspaceDirectory), ".deno-cache"),
        ["NO_COLOR"] = "1"
    };

    protected override CodeLaunch? LaunchFor(string language) => language.ToLowerInvariant() switch
    {
        "javascript" or "js" => new(".js", RunCommand()),
        "typescript" or "ts" or "deno" => new(".ts", RunCommand()),
        _ => null
    };

    protected override (string Program, IReadOnlyList<string> Arguments) InstallCommand(InstallPackagesCommand command) =>
        (denoPath, command switch
        {
            { Global: true } => ["install", "--global", .. command.Flags, .. command.Packages],
            { Packages.Count: > 0 } => ["add", .. command.Flags, .. command.Packages],
            _ => ["install", .. command.Flags]
        });

    private List<string> RunCommand()
    {
        List<string> command = [denoPath, "run", "--no-prompt"];

        var permissions = Config.Permissions ?? new PermissionSettings
        {
            AllowRead = [WorkspacePath.Virtual],
            AllowWrite = [WorkspacePath.Virtual]
        };

        command.AddRange(permissions.AllowRead.SelectMany(Places).Select(path => $"--allow-read={path}"));
        command.AddRange(permissions.AllowWrite.SelectMany(Places).Select(path => $"--allow-write={path}"));
        if (permissions.AllowNet)
        {
            command.Add("--allow-net");
        }

        if (permissions.AllowEnv)
        {
            command.Add("--allow-env");
        }

        if (permissions.AllowRun)
        {
            command.Add("--allow-run");
        }

        return command;
    }

    /// <summary>
    /// A permission holds for the path as written, and code that names a file relatively is checked
    /// by the working directory's real path. The two differ when a link leads to the workspace, as
    /// to macOS's temporary directory, so the workspace is given both ways.
    /// </summary>
    private IEnumerable<string> Places(string path)
    {
        var resolved = WorkspacePath.Resolve(path, Config.WorkspaceDirectory);
        return resolved == WorkspacePath.Resolve(WorkspacePath.Virtual, Config.WorkspaceDirectory)
            ? [resolved, "."]
            : [resolved];
    }
}
