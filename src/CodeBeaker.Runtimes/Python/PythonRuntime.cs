using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Runtimes.Host;

namespace CodeBeaker.Runtimes.Python;

/// <summary>
/// Python 런타임 구현 (Python 3.x 실행)
/// </summary>
public sealed class PythonRuntime : HostToolRuntime
{
    public override string Name => "python";
    public override RuntimeType Type => RuntimeType.Python;
    public override string[] SupportedEnvironments => ["python", "python3", "py"];

    public override RuntimeCapabilities GetCapabilities() => new()
    {
        SupportedCommands = PythonEnvironment.Commands,
        StartupTimeMs = 150, // Python 시작 시간
        MemoryOverheadMB = 50, // Python 메모리 오버헤드
        Isolation = RuntimeIsolation.None,
        SupportsFilesystemPersistence = true,
        SupportsNetworkAccess = true,
        MaxConcurrentExecutions = 60
    };

    private protected override IReadOnlyList<string> ToolNames =>
        OperatingSystem.IsWindows() ? ["python", "python3"] : ["python3", "python"];

    private protected override IEnumerable<string> UsualLocations => OperatingSystem.IsWindows()
        ?
        [
            .. new[] { "Python314", "Python313", "Python312", "Python311", "Python310" }
                .SelectMany(version => new[]
                {
                    InLocalAppData("Programs", "Python", version, "python.exe"),
                    Path.Combine(@"C:\", version, "python.exe")
                }),
            InHome("anaconda3", "python.exe"),
            InHome("miniconda3", "python.exe")
        ]
        :
        [
            "/usr/bin/python3",
            "/usr/local/bin/python3",
            "/opt/homebrew/bin/python3",
            InHome(".pyenv", "shims", "python3"),
            "/usr/bin/python"
        ];

    private protected override string InstallationPage => "https://www.python.org/downloads/";

    private protected override async Task<IExecutionEnvironment> OpenAsync(
        RuntimeConfig config, string toolPath, CancellationToken cancellationToken)
    {
        var environment = new PythonEnvironment(config, toolPath);
        await environment.CreateVirtualEnvironmentAsync(cancellationToken);
        return environment;
    }
}

/// <summary>
/// Python 실행 환경 (프로세스 기반 격리). 세션마다 작업 폴더에 가상 환경을 두고, 코드 · 셸 명령 ·
/// 설치가 모두 그 안의 것을 쓴다.
/// </summary>
internal sealed class PythonEnvironment(RuntimeConfig config, string pythonPath)
    : HostProcessEnvironment(config, RuntimeType.Python)
{
    private string? _virtualEnvironment;

    public static IReadOnlyList<string> Commands { get; } = CommandTypes.AllExcept("start_service");

    public override IReadOnlyList<string> SupportedCommands => Commands;

    private string? VirtualEnvironmentPrograms => _virtualEnvironment is null
        ? null
        : Path.Combine(_virtualEnvironment, OperatingSystem.IsWindows() ? "Scripts" : "bin");

    /// <summary>The virtual environment first, as activating it would have it.</summary>
    protected override IEnumerable<string> ToolDirectories =>
        [.. VirtualEnvironmentPrograms is { } programs ? [programs] : Array.Empty<string>(), Path.GetDirectoryName(pythonPath)!];

    protected override IReadOnlyDictionary<string, string> ToolVariables => _virtualEnvironment is null
        ? base.ToolVariables
        : new Dictionary<string, string> { ["VIRTUAL_ENV"] = _virtualEnvironment };

    private string Interpreter => VirtualEnvironmentPrograms is { } programs
        ? Path.Combine(programs, OperatingSystem.IsWindows() ? "python.exe" : "python")
        : pythonPath;

    protected override CodeLaunch? LaunchFor(string language) => CodeLaunch.For(language) is { Extension: ".py" } launch
        ? launch with { Command = [Interpreter, .. launch.Command.Skip(1)] }
        : null;

    protected override (string Program, IReadOnlyList<string> Arguments) InstallCommand(InstallPackagesCommand command) =>
        (Interpreter, ["-m", "pip", .. CodeLaunch.PipArguments(command)]);

    /// <summary>
    /// Some distributions ship Python without the module that makes one; the session then uses the
    /// host's Python as it is.
    /// </summary>
    public async Task CreateVirtualEnvironmentAsync(CancellationToken cancellationToken)
    {
        var path = Path.Combine(Path.GetFullPath(Config.WorkspaceDirectory), "venv");
        if (!Directory.Exists(path))
        {
            var created = await ExecuteAsync(
                new ExecuteShellCommand { CommandName = pythonPath, Args = ["-m", "venv", path] }, cancellationToken);
            if (!created.Success)
            {
                return;
            }
        }

        _virtualEnvironment = path;
    }
}
