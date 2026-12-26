using System.Formats.Tar;
using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Runtimes.Bun;
using CodeBeaker.Runtimes.Deno;
using CodeBeaker.Runtimes.Docker;
using CodeBeaker.Runtimes.Native;
using CodeBeaker.Runtimes.Node;
using Xunit;

using PythonExecutionRuntime = CodeBeaker.Runtimes.Python.PythonRuntime;

namespace CodeBeaker.Runtimes.Tests;

/// <summary>
/// What a caller may send to a session that runs on this host does not depend on which runtime
/// opened it: the runtimes say which commands they take, take exactly those, and answer with the
/// same shapes. A runtime whose toolchain is absent is skipped.
/// </summary>
public sealed class HostRuntimeCommandsTests : IDisposable
{
    private readonly string _workspace = Path.Combine(Path.GetTempPath(), $"host-commands-{Guid.NewGuid():N}");

    public static TheoryData<string> Runtimes() => new() { "native", "node", "python", "deno", "bun" };

    public void Dispose()
    {
        if (Directory.Exists(_workspace))
        {
            Directory.Delete(_workspace, true);
        }
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public async Task EveryCommandOfTheContract_IsEitherDeclaredOrRefusedByName(string name)
    {
        await using var environment = await OpenAsync(name);
        Command[] commands =
        [
            new ExecuteShellCommand { CommandName = "no-such-program" }, new ExecuteCodeCommand { Language = "cobol" },
            new WriteFileCommand { Path = "a.txt" }, new ReadFileCommand { Path = "a.txt" }, new CreateDirectoryCommand { Path = "d" },
            new CopyFileCommand { Source = "a.txt", Destination = "b.txt" }, new ListFilesCommand(),
            new DiffCommand { OriginalContent = "", ModifiedContent = "" }, new ApplyPatchCommand(), new StartServiceCommand(),
            new InstallPackagesCommand { Flags = ["--help"] },
        ];
        Assert.Equal(new DockerRuntime().GetCapabilities().SupportedCommands.Order(), commands.Select(c => c.Type).Order());

        foreach (var command in commands)
        {
            var result = await environment.ExecuteAsync(command, TestContext.Current.CancellationToken);
            var refused = result.Error?.Contains($"does not support the '{command.Type}' command") == true;
            Assert.True(refused != environment.SupportedCommands.Contains(command.Type), $"{command.Type}: {result.Error}");
        }

        Assert.Equal(Create(name).GetCapabilities().SupportedCommands, environment.SupportedCommands);
    }

    [Theory]
    [MemberData(nameof(Runtimes))]
    public async Task FileCommands_WorkOnTheSessionsWorkspace(string name)
    {
        await using var environment = await OpenAsync(name);

        Assert.Equal(new WriteFileOutput("src/a.txt", 8), await RunAsync(environment, new WriteFileCommand { Path = "src/a.txt", Content = "one\ntwo\n" }));
        await RunAsync(environment, new CopyFileCommand { Source = "src/a.txt", Destination = "src/b.txt" });
        await RunAsync(environment, new ApplyPatchCommand { Patch = "--- src/b.txt\n+++ src/b.txt\n@@ -1,2 +1,2 @@\n one\n-two\n+three\n" });
        Assert.Contains("three", Assert.IsType<ReadFileOutput>(await RunAsync(environment, new ReadFileCommand { Path = "/workspace/src/b.txt" })).Content);
        var diff = Assert.IsType<DiffResult>(await RunAsync(environment, new DiffCommand { OriginalPath = "src/a.txt", ModifiedPath = "src/b.txt" }));
        Assert.Contains("+three", diff.Diff);

        await RunAsync(environment, new CreateDirectoryCommand { Path = "src/empty" });
        var tree = Assert.IsType<ListFilesOutput>(await RunAsync(environment, new ListFilesCommand { Path = "src" })).Tree;
        Assert.Equal(["src/a.txt", "src/b.txt", "src/empty"], tree.Children!.Select(child => child.Path));
    }

    [Fact]
    public async Task AnArchive_IsUnpackedInTheWorkspace_AndNowhereElse()
    {
        await using var environment = await OpenAsync("native");

        var import = await environment.ImportArchiveAsync(Archive("src/a.txt"), "in", TestContext.Current.CancellationToken);
        Assert.True(import.Success, import.Error);
        Assert.Equal("text", Assert.IsType<ReadFileOutput>(await RunAsync(environment, new ReadFileCommand { Path = "in/src/a.txt" })).Content);

        var outside = await environment.ImportArchiveAsync(Archive("../../escaped.txt"), "in", TestContext.Current.CancellationToken);
        Assert.False(outside.Success);
        Assert.False(File.Exists(Path.Combine(_workspace, "..", "escaped.txt")));
    }

    private static MemoryStream Archive(string name)
    {
        var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, leaveOpen: true))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream("text"u8.ToArray()) });
        }

        archive.Position = 0;
        return archive;
    }

    [Theory]
    [InlineData("native", "csharp", "Console.WriteLine(\"ran\"); return 3;")]
    [InlineData("node", "javascript", "console.log('ran'); process.exitCode = 3;")]
    [InlineData("node", "typescript", "const s: string = 'ran'; console.log(s); process.exitCode = 3;")]
    [InlineData("python", "", "import sys\nprint('ran')\nsys.exit(3)")]
    [InlineData("deno", "typescript", "const s: string = 'ran'; console.log(s); Deno.exit(3);")]
    [InlineData("bun", "typescript", "const s: string = 'ran'; console.log(s); process.exitCode = 3;")]
    public async Task Execute_ReportsWhatTheCodeWroteAndItsExitCode_AndLeavesNoFile(string name, string language, string code)
    {
        await using var environment = await OpenAsync(name);

        var result = await environment.ExecuteAsync(
            new ExecuteCodeCommand { Language = language, Code = code }, TestContext.Current.CancellationToken);

        var output = Assert.IsType<ShellCommandOutput>(result.Result);
        Assert.Equal((3, "ran", false), (output.ExitCode, output.Stdout.Trim(), result.Success));
        Assert.Empty(Directory.GetFiles(_workspace, "code_*"));
    }

    [Fact]
    public async Task Execute_StopsAtItsOwnTimeout()
    {
        await using var environment = await OpenAsync("node");

        var result = await environment.ExecuteAsync(
            new ExecuteCodeCommand { Code = "setTimeout(() => {}, 30000)", Timeout = 1 }, TestContext.Current.CancellationToken);

        Assert.Equal((false, "Execution timeout (1s)"), (result.Success, result.Error));
    }

    [Fact]
    public async Task ACommand_StopsAtTheSessionsTimeLimit()
    {
        await using var environment = await OpenAsync("node", commandTimeoutSeconds: 1);

        foreach (Command command in new Command[]
        {
            new ExecuteCodeCommand { Code = "setTimeout(() => {}, 30000)" },
            new ExecuteShellCommand { CommandName = "node", Args = ["-e", "setTimeout(() => {}, 30000)"] },
        })
        {
            var result = await environment.ExecuteAsync(command, TestContext.Current.CancellationToken);
            Assert.Equal((command.Type, false, "Execution timeout (1s)"), (command.Type, result.Success, result.Error));
        }
    }

    /// <summary>
    /// Deno's and Bun's shell commands used to be rewritten: <c>deno x</c> became <c>deno run x</c>,
    /// and Bun took the program's name for a script in the workspace.
    /// </summary>
    [Theory]
    [InlineData("deno", "deno", "eval", "console.log('ran')")]
    [InlineData("bun", "bun", "-e", "console.log('ran')")]
    [InlineData("bun", "git", "--version", null)]
    public async Task ShellCommand_RunsTheProgramItNames(string name, string program, string first, string? second)
    {
        await using var environment = await OpenAsync(name);

        var output = Assert.IsType<ShellCommandOutput>(await RunAsync(
            environment, new ExecuteShellCommand { CommandName = program, Args = second is null ? [first] : [first, second] }));

        Assert.Contains(program == "git" ? "git version" : "ran", output.Stdout);
    }

    [Fact]
    public async Task Deno_CodeReadsTheWorkspaceAndNothingElse()
    {
        await using var environment = await OpenAsync("deno", new PermissionSettings { AllowRead = ["/workspace"], AllowWrite = ["/workspace"] });
        await RunAsync(environment, new WriteFileCommand { Path = "in.txt", Content = "inside" });

        var inside = await environment.ExecuteAsync(
            new ExecuteCodeCommand { Code = "console.log(Deno.readTextFileSync('in.txt'))" }, TestContext.Current.CancellationToken);
        var outside = await environment.ExecuteAsync(
            new ExecuteCodeCommand { Code = "console.log([...Deno.readDirSync('..')].length)" }, TestContext.Current.CancellationToken);

        Assert.True(inside.Success, inside.Error);
        Assert.False(outside.Success);
    }

    [Fact]
    public async Task Python_ShellCommandsUseTheSessionsVirtualEnvironment()
    {
        await using var environment = await OpenAsync("python");

        var output = Assert.IsType<ShellCommandOutput>(await RunAsync(
            environment, new ExecuteShellCommand { CommandName = "python", Args = ["-c", "import sys; print(sys.prefix != sys.base_prefix)"] }));

        Assert.Equal("True", output.Stdout.Trim());
    }

    [Fact]
    public async Task SessionVariables_ReachShellCommands()
    {
        await using var environment = await new NodeRuntime().CreateEnvironmentAsync(
            new RuntimeConfig { Environment = "node", WorkspaceDirectory = _workspace, EnvironmentVariables = { ["GREETING"] = "hello" } },
            TestContext.Current.CancellationToken);

        var output = Assert.IsType<ShellCommandOutput>(await RunAsync(
            environment, new ExecuteShellCommand { CommandName = "node", Args = ["-p", "process.env.GREETING"] }));

        Assert.Equal("hello", output.Stdout.Trim());
    }

    [Fact]
    public async Task ListFiles_ByName_KeepsTheDirectoriesTheFilesAreIn()
    {
        await using var environment = await OpenAsync("native");
        await RunAsync(environment, new WriteFileCommand { Path = "top.cs" });
        await RunAsync(environment, new WriteFileCommand { Path = "a/b/deep.cs" });
        await RunAsync(environment, new WriteFileCommand { Path = "a/other.txt" });
        await RunAsync(environment, new WriteFileCommand { Path = ".git/x.cs" });

        var tree = Assert.IsType<ListFilesOutput>(await RunAsync(environment, new ListFilesCommand { Pattern = "*.cs" })).Tree;

        Assert.Equal(["./a", "./a/b", "./a/b/deep.cs", "./top.cs"], Paths(tree).Order(StringComparer.Ordinal));
    }

    private static IEnumerable<string> Paths(FileTreeNode node) =>
        (node.Children ?? []).SelectMany(child => Paths(child).Prepend(child.Path));

    private async Task<IExecutionEnvironment> OpenAsync(string name, PermissionSettings? permissions = null, int? commandTimeoutSeconds = null)
    {
        var runtime = Create(name);
        Assert.SkipUnless(await runtime.IsAvailableAsync(TestContext.Current.CancellationToken), $"The {name} toolchain is not installed.");
        return await runtime.CreateEnvironmentAsync(
            new RuntimeConfig
            {
                Environment = runtime.Name,
                WorkspaceDirectory = _workspace,
                Permissions = permissions,
                ResourceLimits = new ResourceLimits { TimeoutSeconds = commandTimeoutSeconds },
            },
            TestContext.Current.CancellationToken);
    }

    private static async Task<object?> RunAsync(IExecutionEnvironment environment, Command command)
    {
        var result = await environment.ExecuteAsync(command, TestContext.Current.CancellationToken);
        Assert.True(result.Success, $"{command.Type}: {result.Error}");
        return result.Result;
    }

    private static IExecutionRuntime Create(string name) => name switch
    {
        "native" => new NativeProcessRuntime(),
        "node" => new NodeRuntime(),
        "python" => new PythonExecutionRuntime(),
        "deno" => new DenoRuntime(),
        "bun" => new BunRuntime(),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };
}
