using CodeBeaker.Core.Interfaces;
using CodeBeaker.Runtimes.Host;

namespace CodeBeaker.Runtimes.Native;

/// <summary>
/// Runs shell commands as plain OS processes, with no language-specific interpreter of
/// its own. Fills <see cref="RuntimeType.NativeProcess"/>, which was declared on the
/// <see cref="RuntimeType"/> enum but had no implementing class — every other language
/// runtime here (Deno/Bun/Node/Python) requires that language's toolchain to be
/// installed, so a repository whose build/test tooling isn't one of those (dotnet, go,
/// java, rust, ...) could never get a session at all.
///
/// This runtime has no sandboxing of its own — it is exactly as isolated as the OS
/// process it spawns, no more. <see cref="RuntimeCapabilities.IsolationLevel"/> reports
/// that honestly (lowest of all registered runtimes) so <c>RuntimeSelector</c>'s
/// <c>Security</c>/<c>Balanced</c> preferences naturally prefer a stronger runtime
/// (e.g. Docker) when one supports the requested environment.
/// </summary>
public sealed class NativeProcessRuntime : IExecutionRuntime
{
    public string Name => "native";
    public RuntimeType Type => RuntimeType.NativeProcess;

    /// <summary>
    /// Environments not already served by a dedicated runtime here (Deno/Bun/Node/Python) —
    /// uses the same "csharp"/"cs"/"dotnet", "go"/"golang" names as <c>LanguageCatalog</c>
    /// so a caller can pass either the canonical name or an alias.
    /// </summary>
    public string[] SupportedEnvironments =>
        ["dotnet", "csharp", "cs", "go", "golang", "java", "rust", "native"];

    public RuntimeCapabilities GetCapabilities() => new()
    {
        SupportedCommands = NativeProcessEnvironment.Commands,
        StartupTimeMs = 10,
        MemoryOverheadMB = 5,
        IsolationLevel = 1,
        SupportsFilesystemPersistence = true,
        SupportsNetworkAccess = true,
        MaxConcurrentExecutions = 100,
    };

    // No interpreter of its own to check for — OS process spawning is always available.
    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<IExecutionEnvironment> CreateEnvironmentAsync(
        RuntimeConfig config,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(config.WorkspaceDirectory);

        IExecutionEnvironment environment = new NativeProcessEnvironment(config);
        return Task.FromResult(environment);
    }
}

/// <summary>
/// Shell and file commands, and code in a language this package knows how to start; installing
/// packages differs per toolchain and is a shell command here.
/// </summary>
internal sealed class NativeProcessEnvironment(RuntimeConfig config)
    : HostProcessEnvironment(config, RuntimeType.NativeProcess)
{
    public static IReadOnlyList<string> Commands { get; } = CommandTypes.AllExcept("start_service", "install_packages");

    public override IReadOnlyList<string> SupportedCommands => Commands;

    protected override CodeLaunch? LaunchFor(string language) => CodeLaunch.For(language);
}
