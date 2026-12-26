using System.Formats.Tar;
using System.Security.Cryptography;
using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Integration.Tests.TestHelpers;
using Xunit;

namespace CodeBeaker.Integration.Tests;

/// <summary>
/// Running code and installing packages in a container session, on the images this repository builds.
/// </summary>
public sealed class DockerCodeCommandsLiveTests
{
    [Theory]
    [InlineData("python", "", "import sys\nprint('ran')\nsys.exit(3)")]
    [InlineData("javascript", "", "console.log('ran'); process.exitCode = 3;")]
    [InlineData("javascript", "typescript", "const s: string = 'ran'; console.log(s); process.exitCode = 3;")]
    [InlineData("go", "", "package main\nimport (\"fmt\"; \"os\")\nfunc main() { fmt.Println(\"ran\"); os.Exit(3) }")]
    [InlineData("csharp", "", "Console.WriteLine(\"ran\"); return 3;")]
    public async Task Execute_RunsTheSessionsLanguage_AndLeavesNoFile(string session, string language, string code)
    {
        await using var environment = await OpenAsync(session);

        var result = await environment.ExecuteAsync(
            new ExecuteCodeCommand { Language = language, Code = code }, TestContext.Current.CancellationToken);

        var output = Assert.IsType<ShellCommandOutput>(result.Result);
        // `go run` reports the program's exit code itself and exits 1.
        Assert.Equal(session == "go" ? 1 : 3, output.ExitCode);
        Assert.Equal("ran", output.Stdout.Trim());

        var list = await environment.ExecuteAsync(new ListFilesCommand(), TestContext.Current.CancellationToken);
        Assert.Empty(Assert.IsType<ListFilesOutput>(list.Result).Tree.Children!);
    }

    [Theory]
    [InlineData("python", "import time\ntime.sleep(30)")]
    [InlineData("go", "package main\nimport \"time\"\nfunc main() { time.Sleep(30 * time.Second) }")]
    public async Task Execute_StopsAtItsTimeout(string session, string code)
    {
        await using var environment = await OpenAsync(session);

        var result = await environment.ExecuteAsync(
            new ExecuteCodeCommand { Code = code, Timeout = 3 }, TestContext.Current.CancellationToken);

        Assert.Equal((false, "Execution timeout (3s)"), (result.Success, result.Error));
    }

    [Fact]
    public async Task ACommand_StopsAtTheSessionsTimeLimit()
    {
        await using var environment = await OpenAsync("python", commandTimeoutSeconds: 2);
        var cancellation = TestContext.Current.CancellationToken;

        var shell = await environment.ExecuteAsync(new ExecuteShellCommand { CommandName = "sleep", Args = ["30"] }, cancellation);
        Assert.Equal((false, "Execution timeout (2s)"), (shell.Success, shell.Error));

        var code = await environment.ExecuteAsync(new ExecuteCodeCommand { Code = "import time\ntime.sleep(30)" }, cancellation);
        Assert.Equal((false, "Execution timeout (2s)"), (code.Success, code.Error));

        var longer = await environment.ExecuteAsync(
            new ExecuteCodeCommand { Code = "import time\ntime.sleep(3)\nprint('done')", Timeout = 20 }, cancellation);
        Assert.Equal("done", Assert.IsType<ShellCommandOutput>(longer.Result).Stdout.Trim());

        var quick = await environment.ExecuteAsync(
            new ExecuteShellCommand
            {
                CommandName = "sh",
                Args = ["-c", "echo $PWD $GREETING; exit 3"],
                WorkingDirectory = "/tmp",
                Environment = new() { ["GREETING"] = "hello" },
            },
            cancellation);
        var output = Assert.IsType<ShellCommandOutput>(quick.Result);
        Assert.Equal((3, "/tmp hello"), (output.ExitCode, output.Stdout.Trim()));
    }

    [Theory]
    [InlineData("python", "tomli-w==1.2.0", "import tomli_w\nprint(tomli_w.dumps({'a': 1}))", "a = 1")]
    [InlineData("javascript", "is-odd@3.0.1", "console.log(require('is-odd')(3))", "true")]
    public async Task InstalledPackages_AreThereForTheCode(string session, string package, string code, string expected)
    {
        await using var environment = await OpenAsync(session, network: true);

        var install = await environment.ExecuteAsync(
            new InstallPackagesCommand { Packages = [package] }, TestContext.Current.CancellationToken);
        Assert.True(install.Success, install.Error);

        var run = await environment.ExecuteAsync(new ExecuteCodeCommand { Code = code }, TestContext.Current.CancellationToken);
        Assert.Equal(expected, Assert.IsType<ShellCommandOutput>(run.Result).Stdout.Trim());
    }

    /// <summary>
    /// Larger than any buffer on the way, so it is streamed; and what the session's own user may change
    /// afterwards, whoever packed it.
    /// </summary>
    [Fact]
    public async Task AnArchive_IsUnpackedAsTheSessionsUser()
    {
        await using var environment = await OpenAsync("python");
        var content = new byte[20_000_000];
        new Random(1).NextBytes(content);
        using var archive = new MemoryStream();
        await using (var writer = new TarWriter(archive, leaveOpen: true))
        {
            await writer.WriteEntryAsync(
                new PaxTarEntry(TarEntryType.RegularFile, "data/big.bin") { DataStream = new MemoryStream(content), Uid = 12345, Gid = 12345 },
                TestContext.Current.CancellationToken);
        }

        archive.Position = 0;
        var import = await environment.ImportArchiveAsync(archive, "/workspace/in", TestContext.Current.CancellationToken);
        Assert.True(import.Success, import.Error);

        var check = await environment.ExecuteAsync(
            new ExecuteShellCommand { CommandName = "sh", Args = ["-c", "sha256sum < in/data/big.bin && echo more >> in/data/big.bin"] },
            TestContext.Current.CancellationToken);
        var output = Assert.IsType<ShellCommandOutput>(check.Result);
        Assert.Equal((0, Convert.ToHexStringLower(SHA256.HashData(content))), (output.ExitCode, output.Stdout[..64]));
    }

    [Fact]
    public async Task WhatIsNoArchive_IsRefusedWithTheReason()
    {
        await using var environment = await OpenAsync("python");

        var import = await environment.ImportArchiveAsync(
            new MemoryStream(new byte[1_000_000].Select((_, i) => (byte)(i % 251 + 1)).ToArray()), "/workspace", TestContext.Current.CancellationToken);

        Assert.False(import.Success);
        Assert.Contains("tar", import.Error);
    }

    /// <summary>
    /// Output arrives in pieces that end anywhere, inside a character too.
    /// </summary>
    [Fact]
    public async Task OutputOfAnyLength_KeepsEveryCharacter()
    {
        await using var environment = await OpenAsync("python");
        var text = "a" + string.Concat(Enumerable.Repeat("한글🙂", 20_000));
        await environment.ExecuteAsync(new WriteFileCommand { Path = "long.txt", Content = text }, TestContext.Current.CancellationToken);

        var read = await environment.ExecuteAsync(new ReadFileCommand { Path = "long.txt" }, TestContext.Current.CancellationToken);

        Assert.True(text == Assert.IsType<ReadFileOutput>(read.Result).Content, "The text came back changed.");
    }

    [Fact]
    public async Task ListFiles_ByName_FindsFilesInSubdirectories()
    {
        await using var environment = await OpenAsync("python");
        await environment.ExecuteAsync(new WriteFileCommand { Path = "a/b/deep.py" }, TestContext.Current.CancellationToken);

        var result = await environment.ExecuteAsync(new ListFilesCommand { Pattern = "*.py" }, TestContext.Current.CancellationToken);

        var a = Assert.Single(Assert.IsType<ListFilesOutput>(result.Result).Tree.Children!);
        Assert.Equal("./a/b/deep.py", Assert.Single(Assert.Single(a.Children!).Children!).Path);
    }

    private static async Task<IExecutionEnvironment> OpenAsync(string language, bool network = false, int? commandTimeoutSeconds = null)
    {
        var reason = await DockerTestHelper.GetSkipReasonAsync();
        Assert.SkipWhen(reason is not null, reason ?? string.Empty);

        return await DockerTestHelper.CreateRuntime().CreateEnvironmentAsync(
            new RuntimeConfig
            {
                Environment = language,
                Permissions = new PermissionSettings { AllowNet = network },
                ResourceLimits = new ResourceLimits { TimeoutSeconds = commandTimeoutSeconds },
            },
            TestContext.Current.CancellationToken);
    }
}
