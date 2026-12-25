using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Models;
using CodeBeaker.Core.Sessions;
using CodeBeaker.Integration.Tests.TestHelpers;
using CodeBeaker.Runtimes.Deno;
using Moq;
using Xunit;

namespace CodeBeaker.Integration.Tests;

/// <summary>
/// Session Manager 통합 테스트
/// </summary>
public sealed class SessionManagerTests
{
    private readonly SessionManager _sessionManager;

    private static async Task SkipIfDockerImagesUnavailableAsync()
    {
        var reason = await DockerTestHelper.GetSkipReasonAsync();
        Assert.SkipWhen(reason is not null, reason ?? string.Empty);
    }

    public SessionManagerTests()
    {
        // 실제 Docker Runtime과 Deno Runtime 사용
        var dockerRuntime = DockerTestHelper.CreateRuntime();
        var denoRuntime = new DenoRuntime();

        var runtimes = new List<IExecutionRuntime> { dockerRuntime, denoRuntime };
        var sessionStore = new CodeBeaker.Core.Storage.InMemorySessionStore();
        _sessionManager = new SessionManager(sessionStore, runtimes);
    }

    private Mock<IExecutionRuntime> CreateMockDockerRuntime()
    {
        var mock = new Mock<IExecutionRuntime>();
        mock.Setup(r => r.Name).Returns("docker");
        mock.Setup(r => r.Type).Returns(RuntimeType.Docker);
        mock.Setup(r => r.SupportedEnvironments).Returns(new[] { "python", "javascript", "go", "csharp" });
        mock.Setup(r => r.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

        // CreateEnvironmentAsync는 실제 Docker 컨테이너 대신 Mock 환경 반환
        mock.Setup(r => r.CreateEnvironmentAsync(It.IsAny<RuntimeConfig>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RuntimeConfig config, CancellationToken ct) =>
            {
                var mockEnv = new Mock<IExecutionEnvironment>();
                mockEnv.Setup(e => e.EnvironmentId).Returns(Guid.NewGuid().ToString("N"));
                mockEnv.Setup(e => e.RuntimeType).Returns(RuntimeType.Docker);
                mockEnv.Setup(e => e.State).Returns(EnvironmentState.Ready);
                mockEnv.Setup(e => e.ExecuteAsync(It.IsAny<CodeBeaker.Commands.Models.Command>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new CommandResult
                    {
                        Success = true,
                        Result = "Mock execution",
                        DurationMs = 100
                    });
                mockEnv.Setup(e => e.GetStateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(EnvironmentState.Ready);
                mockEnv.Setup(e => e.CleanupAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
                mockEnv.Setup(e => e.DisposeAsync()).Returns(ValueTask.CompletedTask);
                return mockEnv.Object;
            });

        mock.Setup(r => r.GetCapabilities()).Returns(new RuntimeCapabilities
        {
            StartupTimeMs = 2000,
            MemoryOverheadMB = 250,
            Isolation = RuntimeIsolation.Container,
            SupportsFilesystemPersistence = true,
            SupportsNetworkAccess = true,
            MaxConcurrentExecutions = 50
        });

        return mock;
    }

    [Fact]
    public async Task CreateSession_ShouldCreateActiveSession()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var config = new SessionConfig
        {
            Language = "python",
            IdleTimeoutMinutes = 30,
            MaxLifetimeMinutes = 120
        };

        // Act
        var session = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(session);
        Assert.NotEmpty(session.SessionId);
        Assert.NotEmpty(session.EnvironmentId);
        Assert.Equal("python", session.Language);
        Assert.Equal(SessionState.Active, session.State);
        Assert.Equal(0, session.ExecutionCount);

        // Cleanup
        await _sessionManager.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GetSession_ShouldReturnExistingSession()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var config = new SessionConfig { Language = "python" };
        var created = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);

        // Act
        var retrieved = await _sessionManager.GetSessionAsync(created.SessionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(retrieved);
        Assert.Equal(created.SessionId, retrieved.SessionId);
        Assert.Equal(created.EnvironmentId, retrieved.EnvironmentId);

        // Cleanup
        await _sessionManager.CloseSessionAsync(created.SessionId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GetSession_ShouldReturnNull_ForNonExistentSession()
    {
        // Act
        var session = await _sessionManager.GetSessionAsync("non-existent-id", TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(session);
    }

    [Fact]
    public async Task ExecuteInSession_ShouldExecuteCommand()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var config = new SessionConfig { Language = "python" };
        var session = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);

        var command = new WriteFileCommand
        {
            Path = "/workspace/test.txt",
            Content = "Hello from session test",
            Mode = FileWriteMode.Create
        };

        // Act
        var result = await _sessionManager.ExecuteInSessionAsync(session.SessionId, command, TestContext.Current.CancellationToken);

        // Assert — 세션 상태의 정본은 저장소다. CreateSessionAsync 가 돌려준 인스턴스는
        // 생성 시점의 스냅샷이라 이후 실행이 반영되지 않으므로 다시 읽어 확인한다.
        Assert.NotNull(result);
        Assert.True(result.Success);

        var stored = await _sessionManager.GetSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
        Assert.NotNull(stored);
        Assert.Equal(1, stored!.ExecutionCount);
        Assert.Equal(SessionState.Idle, stored.State);

        // Cleanup
        await _sessionManager.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ExecuteInSession_ShouldMaintainFilesystemState()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var config = new SessionConfig { Language = "python" };
        var session = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);

        // Act 1: Write file
        var writeCmd = new WriteFileCommand
        {
            Path = "/workspace/persistent.txt",
            Content = "This should persist",
            Mode = FileWriteMode.Create
        };
        var writeResult = await _sessionManager.ExecuteInSessionAsync(session.SessionId, writeCmd, TestContext.Current.CancellationToken);

        // Act 2: Read file (in same session)
        var readCmd = new ReadFileCommand
        {
            Path = "/workspace/persistent.txt"
        };
        var readResult = await _sessionManager.ExecuteInSessionAsync(session.SessionId, readCmd, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(writeResult.Success);
        Assert.True(readResult.Success);

        var stored = await _sessionManager.GetSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
        Assert.NotNull(stored);
        Assert.Equal(2, stored!.ExecutionCount);

        // Cleanup
        await _sessionManager.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ExecuteInSession_ShouldThrow_ForClosedSession()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var config = new SessionConfig { Language = "python" };
        var session = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);
        await _sessionManager.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);

        var command = new WriteFileCommand
        {
            Path = "/workspace/test.txt",
            Content = "This should fail"
        };

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await _sessionManager.ExecuteInSessionAsync(session.SessionId, command, TestContext.Current.CancellationToken);
        });
    }

    [Fact]
    public async Task ListSessions_ShouldReturnAllActiveSessions()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var config1 = new SessionConfig { Language = "python" };
        var config2 = new SessionConfig { Language = "javascript" };

        var session1 = await _sessionManager.CreateSessionAsync(config1, TestContext.Current.CancellationToken);
        var session2 = await _sessionManager.CreateSessionAsync(config2, TestContext.Current.CancellationToken);

        // Act
        var sessions = await _sessionManager.ListSessionsAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(sessions);
        Assert.True(sessions.Count >= 2);
        Assert.Contains(sessions, s => s.SessionId == session1.SessionId);
        Assert.Contains(sessions, s => s.SessionId == session2.SessionId);

        // Cleanup
        await _sessionManager.CloseSessionAsync(session1.SessionId, TestContext.Current.CancellationToken);
        await _sessionManager.CloseSessionAsync(session2.SessionId, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CloseSession_ShouldRemoveSession()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var config = new SessionConfig { Language = "python" };
        var session = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);

        // Act
        await _sessionManager.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);

        // Assert
        var retrieved = await _sessionManager.GetSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
        Assert.Null(retrieved);
    }

    [Fact]
    public async Task CleanupExpiredSessions_ShouldRemoveExpiredSessions()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var config = new SessionConfig
        {
            Language = "python",
            IdleTimeoutMinutes = 0, // Expire immediately
            MaxLifetimeMinutes = 120
        };

        var session = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);

        // Wait for expiry
        await Task.Delay(100, TestContext.Current.CancellationToken);

        // Act
        await _sessionManager.CleanupExpiredSessionsAsync(TestContext.Current.CancellationToken);

        // Assert
        var retrieved = await _sessionManager.GetSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
        Assert.Null(retrieved);
    }

    [Fact]
    public async Task UpdateActivity_ShouldPreventTimeout()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var config = new SessionConfig
        {
            Language = "python",
            IdleTimeoutMinutes = 1,
            MaxLifetimeMinutes = 120
        };

        var session = await _sessionManager.CreateSessionAsync(config, TestContext.Current.CancellationToken);
        var command = new WriteFileCommand
        {
            Path = "/workspace/test.txt",
            Content = "Keep alive"
        };

        // Act: Execute command to update activity
        await _sessionManager.ExecuteInSessionAsync(session.SessionId, command, TestContext.Current.CancellationToken);

        // Assert: Session should still exist
        var retrieved = await _sessionManager.GetSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
        Assert.NotNull(retrieved);
        Assert.Equal(SessionState.Idle, retrieved.State);

        // Cleanup
        await _sessionManager.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
    }
}
