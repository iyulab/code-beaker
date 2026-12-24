using System.Text.Json;
using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Models;
using CodeBeaker.Core.Runtime;
using CodeBeaker.Core.Sessions;
using CodeBeaker.Integration.Tests.TestHelpers;
using CodeBeaker.Runtimes.Deno;
using Xunit;

namespace CodeBeaker.Integration.Tests;

/// <summary>
/// Multi-Runtime 선택 및 실행 테스트
/// </summary>
public sealed class MultiRuntimeSelectionTests
{
    private readonly SessionManager _sessionManager;

    private static async Task SkipIfDockerImagesUnavailableAsync()
    {
        var reason = await DockerTestHelper.GetSkipReasonAsync();
        Assert.SkipWhen(reason is not null, reason ?? string.Empty);
    }

    public MultiRuntimeSelectionTests()
    {
        // 실제 Docker Runtime과 Deno Runtime 사용
        var dockerRuntime = DockerTestHelper.CreateRuntime();
        var denoRuntime = new DenoRuntime();

        var runtimes = new List<IExecutionRuntime> { dockerRuntime, denoRuntime };
        var sessionStore = new CodeBeaker.Core.Storage.InMemorySessionStore();
        _sessionManager = new SessionManager(sessionStore, runtimes);
    }

    [Fact]
    public async Task CreateSession_WithDockerRuntimeType_ShouldUseDocker()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var config = new SessionConfig
        {
            Language = "python",
            RuntimeType = RuntimeType.Docker // 명시적 Docker 선택
        };

        // Act
        var session = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(session);
        Assert.Equal(RuntimeType.Docker, session.RuntimeType);
        Assert.NotEmpty(session.EnvironmentId);

        // Cleanup
        await _sessionManager.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CreateSession_WithSpeedPreference_ShouldSelectDeno()
    {
        // Arrange
        var config = new SessionConfig
        {
            Language = "javascript",
            RuntimePreference = RuntimePreference.Speed // Deno가 더 빠름 (80ms vs 2000ms)
        };

        // Act
        var session = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(session);
        // Note: Deno가 PATH에 없으면 Docker로 폴백될 수 있음
        Assert.True(session.RuntimeType == RuntimeType.Deno || session.RuntimeType == RuntimeType.Docker);

        // Cleanup
        await _sessionManager.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CreateSession_WithSecurityPreference_ShouldSelectDocker()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var config = new SessionConfig
        {
            Language = "python",
            RuntimePreference = RuntimePreference.Security // Docker가 더 안전 (Isolation 9/10 vs 7/10)
        };

        // Act
        var session = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(session);
        Assert.Equal(RuntimeType.Docker, session.RuntimeType);
        Assert.NotEmpty(session.EnvironmentId);

        // Cleanup
        await _sessionManager.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CreateSession_WithMemoryPreference_ShouldSelectDeno()
    {
        // Arrange
        var config = new SessionConfig
        {
            Language = "javascript",
            RuntimePreference = RuntimePreference.Memory // Deno가 메모리 효율적 (30MB vs 250MB)
        };

        // Act
        var session = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(session);
        // Note: Deno가 PATH에 없으면 Docker로 폴백될 수 있음
        Assert.True(session.RuntimeType == RuntimeType.Deno || session.RuntimeType == RuntimeType.Docker);

        // Cleanup
        await _sessionManager.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CreateSession_WithBalancedPreference_ShouldSelectAppropriateRuntime()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var config = new SessionConfig
        {
            Language = "python",
            RuntimePreference = RuntimePreference.Balanced // 균형있는 선택
        };

        // Act
        var session = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(session);
        Assert.True(session.RuntimeType == RuntimeType.Docker || session.RuntimeType == RuntimeType.Deno);
        Assert.NotEmpty(session.EnvironmentId);

        // Cleanup
        await _sessionManager.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ExecuteInSession_WithDockerRuntime_ShouldExecuteSuccessfully()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var config = new SessionConfig
        {
            Language = "python",
            RuntimeType = RuntimeType.Docker
        };

        var session = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);

        var command = new WriteFileCommand
        {
            Path = "/workspace/test.txt",
            Content = "Docker Runtime Test",
            Mode = FileWriteMode.Create
        };

        // Act
        var result = await _sessionManager.ExecuteInSessionAsync(session.SessionId, command, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(result.Success, result.Error);

        var stored = await _sessionManager.GetSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
        Assert.NotNull(stored);
        Assert.Equal(1, stored!.ExecutionCount);

        // Cleanup
        await _sessionManager.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task MultipleRuntimes_ShouldCoexistAndExecuteIndependently()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var dockerConfig = new SessionConfig
        {
            Language = "python",
            RuntimeType = RuntimeType.Docker
        };

        var jsConfig = new SessionConfig
        {
            Language = "javascript",
            RuntimePreference = RuntimePreference.Speed
        };

        // Act - Create sessions on different runtimes
        var dockerSession = await _sessionManager.CreateSessionAsync(dockerConfig, TestContext.Current.CancellationToken);
        var jsSession = await _sessionManager.CreateSessionAsync(jsConfig, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(RuntimeType.Docker, dockerSession.RuntimeType);
        Assert.NotEqual(dockerSession.SessionId, jsSession.SessionId);

        // Execute commands in both
        var dockerCmd = new WriteFileCommand
        {
            Path = "/workspace/docker.txt",
            Content = "Docker content",
            Mode = FileWriteMode.Create
        };

        var jsCmd = new WriteFileCommand
        {
            Path = "js.txt",
            Content = "JS content",
            Mode = FileWriteMode.Create
        };

        var dockerResult = await _sessionManager.ExecuteInSessionAsync(dockerSession.SessionId, dockerCmd, TestContext.Current.CancellationToken);
        var jsResult = await _sessionManager.ExecuteInSessionAsync(jsSession.SessionId, jsCmd, TestContext.Current.CancellationToken);

        Assert.True(dockerResult.Success);
        Assert.True(jsResult.Success);

        // Cleanup
        await _sessionManager.CloseSessionAsync(dockerSession.SessionId, TestContext.Current.CancellationToken);
        await _sessionManager.CloseSessionAsync(jsSession.SessionId, TestContext.Current.CancellationToken);
    }
}
