using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Models;
using CodeBeaker.Core.Runtime;
using CodeBeaker.Core.Sessions;
using CodeBeaker.Core.Storage;
using CodeBeaker.Integration.Tests.TestHelpers;
using CodeBeaker.Runtimes.Docker;
using Moq;
using Xunit;

namespace CodeBeaker.Integration.Tests;

/// <summary>
/// A session that names an image runs on that image or does not open. It used to open on the
/// language's default image, or on a runtime without images, and say nothing.
/// </summary>
public sealed class SessionImageTests
{
    [Fact]
    public async Task ASessionThatNamesAnImage_OpensOnTheDockerRuntimeWithThatImage()
    {
        RuntimeConfig? received = null;
        var docker = Runtime(RuntimeType.Docker, startupMs: 2000, config => received = config);
        var faster = Runtime(RuntimeType.Deno, startupMs: 1, _ => { });
        var sessions = new SessionManager(new InMemorySessionStore(), [faster, docker]);

        var session = await sessions.CreateSessionAsync(new SessionConfig
        {
            Language = "python",
            RuntimePreference = RuntimePreference.Speed,
            DockerImage = "example.test/tools:1",
        }, TestContext.Current.CancellationToken);

        Assert.Equal(RuntimeType.Docker, session.RuntimeType);
        Assert.Equal("example.test/tools:1", received?.Image);
    }

    [Fact]
    public async Task AnImageWithAnotherRuntime_IsRefused()
    {
        var opened = false;
        var sessions = new SessionManager(
            new InMemorySessionStore(), [Runtime(RuntimeType.Deno, startupMs: 1, _ => opened = true)]);

        await Assert.ThrowsAsync<ArgumentException>(() => sessions.CreateSessionAsync(new SessionConfig
        {
            Language = "python",
            RuntimeType = RuntimeType.Deno,
            DockerImage = "example.test/tools:1",
        }, TestContext.Current.CancellationToken));
        Assert.False(opened);
    }

    [Fact]
    public async Task ASessionImage_IsRefusedUnlessTheHostAllowsIt()
    {
        await SkipWithoutImagesAsync();

        // An image that is on the host, so that only the missing permission can refuse it.
        var config = new RuntimeConfig
        {
            Environment = "python",
            Image = DockerTestHelper.LocalImages.ImageFor(CodeBeaker.Runtimes.LanguageCatalog.Resolve("javascript")),
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => DockerTestHelper.CreateRuntime().CreateEnvironmentAsync(config, TestContext.Current.CancellationToken));
        Assert.Contains(nameof(DockerRuntimeOptions.AllowSessionImage), error.Message);

        var options = DockerTestHelper.LocalImages;
        options.AllowSessionImage = true;
        await using var environment = await new DockerRuntime(options).CreateEnvironmentAsync(config, TestContext.Current.CancellationToken);

        // `node` exists in the named image and not in the default one for the language.
        var result = await environment.ExecuteAsync(new CodeBeaker.Commands.Models.ExecuteShellCommand { CommandName = "node", Args = ["--version"] }, TestContext.Current.CancellationToken);
        Assert.True(result.Success, result.Error);
    }

    /// <summary>The first thing a new machine meets when its images are missing, so the message has to say what to set.</summary>
    [Fact]
    public async Task AnImageThatCannotBePulled_NamesTheImageAndTheSetting()
    {
        await SkipWithoutImagesAsync();

        // A registry port nothing listens on: the pull fails at once, without leaving the machine.
        var runtime = new DockerRuntime(new DockerRuntimeOptions { ImageRegistry = "localhost:1/none", ImageTag = "v0" });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => runtime.CreateEnvironmentAsync(new RuntimeConfig { Environment = "python" }, TestContext.Current.CancellationToken));

        Assert.Contains("localhost:1/none/codebeaker-python:v0", error.Message);
        Assert.Contains("could not be pulled:", error.Message);
        Assert.Contains(nameof(DockerRuntimeOptions.ImageRegistry), error.Message);
    }

    private static async Task SkipWithoutImagesAsync()
    {
        var reason = await DockerTestHelper.GetSkipReasonAsync();
        Assert.SkipWhen(reason is not null, reason ?? string.Empty);
    }

    private static IExecutionRuntime Runtime(RuntimeType type, int startupMs, Action<RuntimeConfig> onCreate)
    {
        var environment = new Mock<IExecutionEnvironment>();
        environment.Setup(e => e.EnvironmentId).Returns("environment");
        environment.Setup(e => e.RuntimeType).Returns(type);

        var runtime = new Mock<IExecutionRuntime>();
        runtime.Setup(r => r.Name).Returns(type.ToString());
        runtime.Setup(r => r.Type).Returns(type);
        runtime.Setup(r => r.SupportedEnvironments).Returns(["python"]);
        runtime.Setup(r => r.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        runtime.Setup(r => r.GetCapabilities()).Returns(new RuntimeCapabilities { StartupTimeMs = startupMs });
        runtime.Setup(r => r.CreateEnvironmentAsync(It.IsAny<RuntimeConfig>(), It.IsAny<CancellationToken>()))
            .Callback((RuntimeConfig config, CancellationToken _) => onCreate(config))
            .ReturnsAsync(environment.Object);
        return runtime.Object;
    }
}
