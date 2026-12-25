using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Runtimes.Host;

namespace CodeBeaker.Runtimes.Node;

/// <summary>
/// Node.js 런타임 구현
/// </summary>
public sealed class NodeRuntime : HostToolRuntime
{
    public override string Name => "node";
    public override RuntimeType Type => RuntimeType.NodeJs;
    public override string[] SupportedEnvironments => ["node", "nodejs", "javascript", "typescript"];

    public override RuntimeCapabilities GetCapabilities() => new()
    {
        SupportedCommands = NodeEnvironment.Commands,
        StartupTimeMs = 100,
        MemoryOverheadMB = 40,
        Isolation = RuntimeIsolation.None,
        SupportsFilesystemPersistence = true,
        SupportsNetworkAccess = true,
        MaxConcurrentExecutions = 80
    };

    private protected override IReadOnlyList<string> ToolNames => ["node"];

    private protected override IEnumerable<string> UsualLocations => OperatingSystem.IsWindows()
        ? [InProgramFiles("nodejs", "node.exe"), @"C:\Program Files (x86)\nodejs\node.exe"]
        : ["/opt/homebrew/bin/node", "/usr/local/bin/node", "/usr/bin/node"];

    private protected override string InstallationPage => "https://nodejs.org/";

    private protected override Task<IExecutionEnvironment> OpenAsync(
        RuntimeConfig config, string toolPath, CancellationToken cancellationToken) =>
        Task.FromResult<IExecutionEnvironment>(new NodeEnvironment(config, toolPath));
}

/// <summary>
/// Node.js 실행 환경 (프로세스 기반 격리)
/// </summary>
internal sealed class NodeEnvironment(RuntimeConfig config, string nodePath)
    : HostProcessEnvironment(config, RuntimeType.NodeJs)
{
    public static IReadOnlyList<string> Commands { get; } = CommandTypes.AllExcept("start_service");

    public override IReadOnlyList<string> SupportedCommands => Commands;

    protected override IEnumerable<string> ToolDirectories => [Path.GetDirectoryName(nodePath)!];

    protected override CodeLaunch? LaunchFor(string language) =>
        CodeLaunch.For(language) is { Command: ["node"] } launch ? launch : null;

    protected override (string Program, IReadOnlyList<string> Arguments) InstallCommand(InstallPackagesCommand command) =>
        ("npm", CodeLaunch.NpmArguments(command));
}
