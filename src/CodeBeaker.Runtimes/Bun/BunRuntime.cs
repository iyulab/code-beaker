using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Runtimes.Host;

namespace CodeBeaker.Runtimes.Bun;

/// <summary>
/// Bun 런타임 구현 (초고속 JavaScript/TypeScript)
/// </summary>
public sealed class BunRuntime : HostToolRuntime
{
    public override string Name => "bun";
    public override RuntimeType Type => RuntimeType.Bun;
    public override string[] SupportedEnvironments => ["bun", "typescript", "javascript", "nodejs"];

    public override RuntimeCapabilities GetCapabilities() => new()
    {
        SupportedCommands = BunEnvironment.Commands,
        StartupTimeMs = 50, // Bun은 매우 빠름
        MemoryOverheadMB = 25, // 매우 적은 메모리
        IsolationLevel = 7, // Deno와 유사한 권한 기반
        SupportsFilesystemPersistence = true,
        SupportsNetworkAccess = true,
        MaxConcurrentExecutions = 150 // 경량이므로 많은 동시 실행 가능
    };

    private protected override IReadOnlyList<string> ToolNames => ["bun"];

    private protected override IEnumerable<string> UsualLocations => OperatingSystem.IsWindows()
        ? [InHome(".bun", "bin", "bun.exe"), InLocalAppData("bun", "bun.exe"), InProgramFiles("bun", "bun.exe"), @"C:\bun\bun.exe"]
        : [InHome(".bun", "bin", "bun"), "/opt/homebrew/bin/bun", "/usr/local/bin/bun", "/usr/bin/bun"];

    private protected override string InstallationPage => "https://bun.sh/";

    private protected override Task<IExecutionEnvironment> OpenAsync(
        RuntimeConfig config, string toolPath, CancellationToken cancellationToken) =>
        Task.FromResult<IExecutionEnvironment>(new BunEnvironment(config, toolPath));
}

/// <summary>
/// Bun 실행 환경
/// </summary>
internal sealed class BunEnvironment(RuntimeConfig config, string bunPath)
    : HostProcessEnvironment(config, RuntimeType.Bun)
{
    public static IReadOnlyList<string> Commands { get; } = CommandTypes.AllExcept("start_service");

    public override IReadOnlyList<string> SupportedCommands => Commands;

    protected override IEnumerable<string> ToolDirectories => [Path.GetDirectoryName(bunPath)!];

    protected override IReadOnlyDictionary<string, string> ToolVariables => new Dictionary<string, string>
    {
        ["BUN_INSTALL"] = Path.Combine(Path.GetFullPath(Config.WorkspaceDirectory), ".bun-cache")
    };

    /// <summary>
    /// Bun reads a file by its extension, so the extension follows the language: TypeScript in a
    /// .js file is rejected at its first type annotation.
    /// </summary>
    protected override CodeLaunch? LaunchFor(string language) => language.ToLowerInvariant() switch
    {
        "javascript" or "js" or "node" or "nodejs" => new(".js", [bunPath, "run"]),
        "typescript" or "ts" or "bun" => new(".ts", [bunPath, "run"]),
        _ => null
    };

    protected override (string Program, IReadOnlyList<string> Arguments) InstallCommand(InstallPackagesCommand command) =>
        (bunPath, command switch
        {
            { Global: true } => ["add", "--global", .. command.Flags, .. command.Packages],
            { Packages.Count: > 0 } => ["add", .. command.Flags, .. command.Packages],
            _ => ["install", .. command.Flags]
        });
}
