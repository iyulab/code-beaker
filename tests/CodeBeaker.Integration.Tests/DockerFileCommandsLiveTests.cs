using System.Security.Cryptography;
using System.Text;
using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Integration.Tests.TestHelpers;
using CodeBeaker.Runtimes;
using CodeBeaker.Runtimes.Docker;
using Xunit;

namespace CodeBeaker.Integration.Tests;

/// <summary>
/// The Docker runtime's file commands against a real container. For <see cref="WriteFileCommand"/>:
/// what lands in the file is exactly what was sent, whatever its size, and the command reports
/// success only once the file is complete. For every command: a failure is reported as one. A mock of the Docker client cannot show this — the content crosses a real exec
/// stdin stream, and the failure modes (a writer blocked on output nobody reads, a result
/// returned before the writer has finished) only exist on the real stream.
/// </summary>
public sealed class DockerFileCommandsLiveTests
{
    public static TheoryData<string> Languages() => [.. LanguageCatalog.Names];

    /// <summary>
    /// Every sandbox image hands its working directory to the non-root user it runs as. The
    /// Python and Node.js images once created <c>/workspace</c> as root and then switched user,
    /// so nothing could be written there.
    /// </summary>
    [Theory]
    [MemberData(nameof(Languages))]
    public async Task WriteFile_IntoTheWorkingDirectory_WorksInEverySandboxImage(string language)
    {
        var reason = await DockerTestHelper.GetSkipReasonAsync();
        Assert.SkipWhen(reason is not null, reason ?? string.Empty);

        await using var environment = await DockerTestHelper.CreateRuntime().CreateEnvironmentAsync(new RuntimeConfig { Environment = language }, TestContext.Current.CancellationToken);

        var write = await environment.ExecuteAsync(new WriteFileCommand { Path = "probe.txt", Content = language }, TestContext.Current.CancellationToken);

        Assert.True(write.Success, write.Error);
        Assert.Equal(Sha256(Encoding.UTF8.GetBytes(language)), await Sha256InContainerAsync(environment, "probe.txt"));
    }

    [Fact]
    public async Task WriteFile_LargerThanAPipeBuffer_LandsIntact()
    {
        await using var environment = await CreateEnvironmentAsync();

        // Several times a 64 KiB pipe buffer, so a writer echoing to an undrained stream stalls.
        var content = string.Concat(Enumerable.Repeat("0123456789abcdef", 64 * 1024));

        var write = await WithTimeout(environment.ExecuteAsync(
            new WriteFileCommand { Path = "large.txt", Content = content }, TestContext.Current.CancellationToken));

        Assert.True(write.Success, write.Error);
        Assert.Equal(Sha256(Encoding.UTF8.GetBytes(content)), await Sha256InContainerAsync(environment, "large.txt"));
    }

    [Fact]
    public async Task WriteFile_Append_AddsToTheExistingFile()
    {
        await using var environment = await CreateEnvironmentAsync();

        await environment.ExecuteAsync(new WriteFileCommand { Path = "log.txt", Content = "first\n" }, TestContext.Current.CancellationToken);
        var append = await environment.ExecuteAsync(new WriteFileCommand { Path = "log.txt", Content = "second\n", Mode = FileWriteMode.Append }, TestContext.Current.CancellationToken);

        Assert.True(append.Success, append.Error);
        Assert.Equal(Sha256(Encoding.UTF8.GetBytes("first\nsecond\n")), await Sha256InContainerAsync(environment, "log.txt"));
    }

    [Fact]
    public async Task WriteFile_Create_ReplacesAnExistingFile()
    {
        await using var environment = await CreateEnvironmentAsync();

        await environment.ExecuteAsync(new WriteFileCommand { Path = "a.txt", Content = "a much longer original\n" }, TestContext.Current.CancellationToken);
        var create = await environment.ExecuteAsync(new WriteFileCommand { Path = "a.txt", Content = "short\n" }, TestContext.Current.CancellationToken);

        Assert.True(create.Success, create.Error);
        Assert.Equal(Sha256(Encoding.UTF8.GetBytes("short\n")), await Sha256InContainerAsync(environment, "a.txt"));
    }

    [Fact]
    public async Task WriteFile_IntoAMissingDirectory_CreatesIt()
    {
        await using var environment = await CreateEnvironmentAsync();

        var write = await environment.ExecuteAsync(new WriteFileCommand { Path = "no/such/dir/file.txt", Content = "x" }, TestContext.Current.CancellationToken);

        Assert.True(write.Success, write.Error);
        Assert.Equal(Sha256(Encoding.UTF8.GetBytes("x")), await Sha256InContainerAsync(environment, "no/such/dir/file.txt"));
    }

    [Fact]
    public async Task WriteFile_WhereTheSandboxUserCannotWrite_FailsInsteadOfReportingSuccess()
    {
        await using var environment = await CreateEnvironmentAsync();

        var write = await environment.ExecuteAsync(new WriteFileCommand { Path = "/etc/codebeaker-test", Content = "x" }, TestContext.Current.CancellationToken);

        Assert.False(write.Success);
        Assert.Contains("denied", write.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WriteFile_Base64_LandsAsTheExactBytes()
    {
        await using var environment = await CreateEnvironmentAsync();

        // Every byte value, NUL included, and more than a pipe buffer of them.
        var bytes = new byte[512 * 1024];
        new Random(155).NextBytes(bytes);
        bytes[0] = 0;

        var write = await WithTimeout(environment.ExecuteAsync(new WriteFileCommand
        {
            Path = "blob.bin",
            Content = Convert.ToBase64String(bytes),
            Encoding = FileContentEncoding.Base64
        }, TestContext.Current.CancellationToken));

        Assert.True(write.Success, write.Error);
        Assert.Equal(Sha256(bytes), await Sha256InContainerAsync(environment, "blob.bin"));
    }

    [Fact]
    public async Task WriteFile_Base64_ThatIsNotBase64_FailsWithoutWriting()
    {
        await using var environment = await CreateEnvironmentAsync();

        var write = await environment.ExecuteAsync(new WriteFileCommand
        {
            Path = "bad.bin",
            Content = "not base64!",
            Encoding = FileContentEncoding.Base64
        }, TestContext.Current.CancellationToken);

        Assert.False(write.Success);
        var exists = await environment.ExecuteAsync(new ExecuteShellCommand { CommandName = "test", Args = ["-e", "bad.bin"] }, TestContext.Current.CancellationToken);
        Assert.False(exists.Success);
    }

    [Fact]
    public async Task ReadFile_ThatDoesNotExist_FailsInsteadOfReturningEmptyContent()
    {
        await using var environment = await CreateEnvironmentAsync();

        var read = await environment.ExecuteAsync(new ReadFileCommand { Path = "missing.txt" }, TestContext.Current.CancellationToken);

        Assert.False(read.Success);
        Assert.Contains("missing.txt", read.Error);
    }

    [Fact]
    public async Task WriteFile_PathStartingWithADash_IsTakenAsAPath()
    {
        await using var environment = await CreateEnvironmentAsync();

        var write = await environment.ExecuteAsync(new WriteFileCommand { Path = "--version", Content = "data" }, TestContext.Current.CancellationToken);

        Assert.True(write.Success, write.Error);
        Assert.Equal(Sha256(Encoding.UTF8.GetBytes("data")), await Sha256InContainerAsync(environment, "./--version"));
    }

    [Fact]
    public async Task ListFiles_ReturnsWhatIsThere_AndFailsOnAMissingDirectory()
    {
        await using var environment = await CreateEnvironmentAsync();
        await environment.ExecuteAsync(new WriteFileCommand { Path = "tree/a.txt", Content = "a" }, TestContext.Current.CancellationToken);

        var listed = await environment.ExecuteAsync(new ListFilesCommand { Path = "tree" }, TestContext.Current.CancellationToken);
        var missing = await environment.ExecuteAsync(new ListFilesCommand { Path = "no-such-dir" }, TestContext.Current.CancellationToken);

        Assert.True(listed.Success, listed.Error);
        Assert.Contains("a.txt", System.Text.Json.JsonSerializer.Serialize(listed.Result));
        Assert.False(missing.Success);
        Assert.Contains("no-such-dir", missing.Error);
    }

    [Fact]
    public async Task CreateDirectory_MakesNestedDirectories_AndNonRecursiveFailsWithoutAParent()
    {
        await using var environment = await CreateEnvironmentAsync();

        var nested = await environment.ExecuteAsync(new CreateDirectoryCommand { Path = "a/b/c" }, TestContext.Current.CancellationToken);
        var orphan = await environment.ExecuteAsync(new CreateDirectoryCommand { Path = "x/y", Recursive = false }, TestContext.Current.CancellationToken);

        Assert.True(nested.Success, nested.Error);
        Assert.True((await ShellAsync(environment, "test", "-d", "a/b/c")).Success);
        Assert.False(orphan.Success);
        Assert.False(string.IsNullOrEmpty(orphan.Error));
    }

    [Fact]
    public async Task CopyFile_Copies_KeepsAnExistingDestinationWithoutOverwrite_AndFailsOnAMissingSource()
    {
        await using var environment = await CreateEnvironmentAsync();
        await environment.ExecuteAsync(new WriteFileCommand { Path = "src.txt", Content = "source" }, TestContext.Current.CancellationToken);
        await environment.ExecuteAsync(new WriteFileCommand { Path = "kept.txt", Content = "kept" }, TestContext.Current.CancellationToken);

        var copy = await environment.ExecuteAsync(new CopyFileCommand { Source = "src.txt", Destination = "copy.txt" }, TestContext.Current.CancellationToken);
        var noOverwrite = await environment.ExecuteAsync(new CopyFileCommand { Source = "src.txt", Destination = "kept.txt", Overwrite = false }, TestContext.Current.CancellationToken);
        var missing = await environment.ExecuteAsync(new CopyFileCommand { Source = "absent.txt", Destination = "other.txt" }, TestContext.Current.CancellationToken);

        Assert.True(copy.Success, copy.Error);
        Assert.Equal(Sha256(Encoding.UTF8.GetBytes("source")), await Sha256InContainerAsync(environment, "copy.txt"));
        Assert.True(noOverwrite.Success, noOverwrite.Error);
        Assert.Equal(Sha256(Encoding.UTF8.GetBytes("kept")), await Sha256InContainerAsync(environment, "kept.txt"));
        Assert.False(missing.Success);
        Assert.Contains("absent.txt", missing.Error);
    }

    [Fact]
    public async Task DiffThenApplyPatch_BetweenFilesInTheContainer_RewritesTheTarget()
    {
        await using var environment = await CreateEnvironmentAsync();
        await environment.ExecuteAsync(new WriteFileCommand { Path = "before.txt", Content = "one\ntwo\nthree\n" }, TestContext.Current.CancellationToken);
        await environment.ExecuteAsync(new WriteFileCommand { Path = "after.txt", Content = "one\nTWO\nthree\n" }, TestContext.Current.CancellationToken);

        var diff = await environment.ExecuteAsync(new DiffCommand { OriginalPath = "before.txt", ModifiedPath = "after.txt" }, TestContext.Current.CancellationToken);
        Assert.True(diff.Success, diff.Error);
        var diffResult = Assert.IsType<DiffResult>(diff.Result);
        Assert.False(diffResult.Identical);

        var patch = await environment.ExecuteAsync(new ApplyPatchCommand { Patch = diffResult.Diff, TargetPath = "before.txt" }, TestContext.Current.CancellationToken);

        Assert.True(patch.Success, patch.Error);
        Assert.Equal(Sha256(Encoding.UTF8.GetBytes("one\nTWO\nthree\n")), await Sha256InContainerAsync(environment, "before.txt"));
    }

    [Fact]
    public async Task Diff_WithAMissingFile_Fails()
    {
        await using var environment = await CreateEnvironmentAsync();

        var diff = await environment.ExecuteAsync(new DiffCommand { OriginalPath = "absent.txt", ModifiedContent = "x" }, TestContext.Current.CancellationToken);

        Assert.False(diff.Success);
    }

    private static Task<CommandResult> ShellAsync(IExecutionEnvironment environment, string command, params string[] args) =>
        environment.ExecuteAsync(new ExecuteShellCommand { CommandName = command, Args = [.. args] });

    private static async Task<IExecutionEnvironment> CreateEnvironmentAsync()
    {
        var reason = await DockerTestHelper.GetSkipReasonAsync();
        Assert.SkipWhen(reason is not null, reason ?? string.Empty);

        return await DockerTestHelper.CreateRuntime().CreateEnvironmentAsync(new RuntimeConfig { Environment = "python" });
    }

    private static async Task<string> Sha256InContainerAsync(IExecutionEnvironment environment, string path)
    {
        var result = await environment.ExecuteAsync(
            new ExecuteShellCommand { CommandName = "sha256sum", Args = ["--", path] });
        var output = Assert.IsType<ShellCommandOutput>(result.Result);
        Assert.True(result.Success, output.Stderr);
        return output.Stdout.Split(' ')[0];
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<CommandResult> WithTimeout(Task<CommandResult> task)
    {
        var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(30)));
        Assert.True(finished == task, "The write did not complete within 30 seconds");
        return await task;
    }
}
