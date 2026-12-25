using System.Text.Json;
using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Sessions;
using CodeBeaker.Integration.Tests.TestHelpers;
using CodeBeaker.JsonRpc;
using CodeBeaker.JsonRpc.Handlers;
using CodeBeaker.JsonRpc.Models;
using CodeBeaker.Runtimes.Deno;
using Moq;
using Xunit;

namespace CodeBeaker.Integration.Tests;

/// <summary>
/// Session JSON-RPC 통합 테스트
/// </summary>
public sealed class SessionJsonRpcTests
{
    private readonly SessionManager _sessionManager;
    private readonly JsonRpcRouter _router;

    private static async Task SkipIfDockerImagesUnavailableAsync()
    {
        var reason = await DockerTestHelper.GetSkipReasonAsync();
        Assert.SkipWhen(reason is not null, reason ?? string.Empty);
    }

    public SessionJsonRpcTests()
    {
        // 실제 Docker Runtime과 Deno Runtime 사용
        var dockerRuntime = DockerTestHelper.CreateRuntime();
        var denoRuntime = new DenoRuntime();

        var runtimes = new List<IExecutionRuntime> { dockerRuntime, denoRuntime };
        var sessionStore = new CodeBeaker.Core.Storage.InMemorySessionStore();
        _sessionManager = new SessionManager(sessionStore, runtimes);
        _router = new JsonRpcRouter();

        // Register session handlers
        _router.RegisterHandler(new SessionCreateHandler(_sessionManager));
        _router.RegisterHandler(new SessionExecuteHandler(_sessionManager));
        _router.RegisterHandler(new SessionCloseHandler(_sessionManager));
        _router.RegisterHandler(new SessionListHandler(_sessionManager));
    }

    [Fact]
    public async Task SessionCreate_ShouldReturnSessionInfo()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var request = new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 1,
            Method = "session.create",
            Params = new
            {
                language = "python",
                idleTimeoutMinutes = 30,
                maxLifetimeMinutes = 120
            }
        };

        // Act
        var response = await _router.ProcessRequestAsync(request, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(response);
        Assert.Null(response.Error);
        Assert.NotNull(response.Result);

        var json = JsonSerializer.Serialize(response.Result);
        var result = JsonSerializer.Deserialize<JsonElement>(json);

        Assert.True(result.TryGetProperty("sessionId", out var sessionId));
        Assert.False(string.IsNullOrEmpty(sessionId.GetString()));

        // Cleanup
        var closeRequest = new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 2,
            Method = "session.close",
            Params = new { sessionId = sessionId.GetString() }
        };
        await _router.ProcessRequestAsync(closeRequest, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SessionExecute_ShouldExecuteCommand()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        // 1. Create session
        var createRequest = new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 1,
            Method = "session.create",
            Params = new { language = "python" }
        };

        var createResponse = await _router.ProcessRequestAsync(createRequest, TestContext.Current.CancellationToken);
        var createJson = JsonSerializer.Serialize(createResponse!.Result);
        var createResult = JsonSerializer.Deserialize<JsonElement>(createJson);
        var sessionId = createResult.GetProperty("sessionId").GetString();

        // 2. Execute command
        var executeRequest = new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 2,
            Method = "session.execute",
            Params = new
            {
                sessionId,
                command = new
                {
                    type = "write_file",
                    path = "/workspace/test.txt",
                    content = "Hello JSON-RPC",
                    mode = "Create"
                }
            }
        };

        // Act
        var executeResponse = await _router.ProcessRequestAsync(executeRequest, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(executeResponse);
        Assert.Null(executeResponse.Error);

        var executeJson = JsonSerializer.Serialize(executeResponse.Result);
        var executeResult = JsonSerializer.Deserialize<JsonElement>(executeJson);

        Assert.True(executeResult.TryGetProperty("success", out var success));
        Assert.True(success.GetBoolean());

        // Cleanup
        var closeRequest = new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 3,
            Method = "session.close",
            Params = new { sessionId }
        };
        await _router.ProcessRequestAsync(closeRequest, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SessionList_ShouldReturnActiveSessions()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        // Create 2 sessions
        var create1 = new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 1,
            Method = "session.create",
            Params = new { language = "python" }
        };

        var create2 = new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 2,
            Method = "session.create",
            Params = new { language = "javascript" }
        };

        var response1 = await _router.ProcessRequestAsync(create1, TestContext.Current.CancellationToken);
        var response2 = await _router.ProcessRequestAsync(create2, TestContext.Current.CancellationToken);

        var json1 = JsonSerializer.Serialize(response1!.Result);
        var json2 = JsonSerializer.Serialize(response2!.Result);
        var result1 = JsonSerializer.Deserialize<JsonElement>(json1);
        var result2 = JsonSerializer.Deserialize<JsonElement>(json2);
        var sessionId1 = result1.GetProperty("sessionId").GetString();
        var sessionId2 = result2.GetProperty("sessionId").GetString();

        // Act
        var listRequest = new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 3,
            Method = "session.list",
            Params = new { }
        };

        var listResponse = await _router.ProcessRequestAsync(listRequest, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(listResponse);
        Assert.Null(listResponse.Error);

        var listJson = JsonSerializer.Serialize(listResponse.Result);
        var listResult = JsonSerializer.Deserialize<JsonElement>(listJson);

        Assert.True(listResult.TryGetProperty("count", out var count));
        Assert.True(count.GetInt32() >= 2);

        Assert.True(listResult.TryGetProperty("sessions", out var sessions));
        var sessionArray = sessions.EnumerateArray().ToList();
        Assert.True(sessionArray.Count >= 2);

        // Cleanup
        await _router.ProcessRequestAsync(new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 4,
            Method = "session.close",
            Params = new { sessionId = sessionId1 }
        }, TestContext.Current.CancellationToken);

        await _router.ProcessRequestAsync(new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 5,
            Method = "session.close",
            Params = new { sessionId = sessionId2 }
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SessionClose_ShouldCloseSession()
    {
        await SkipIfDockerImagesUnavailableAsync();

        // Arrange
        var createRequest = new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 1,
            Method = "session.create",
            Params = new { language = "python" }
        };

        var createResponse = await _router.ProcessRequestAsync(createRequest, TestContext.Current.CancellationToken);
        var createJson = JsonSerializer.Serialize(createResponse!.Result);
        var createResult = JsonSerializer.Deserialize<JsonElement>(createJson);
        var sessionId = createResult.GetProperty("sessionId").GetString();

        // Act
        var closeRequest = new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 2,
            Method = "session.close",
            Params = new { sessionId }
        };

        var closeResponse = await _router.ProcessRequestAsync(closeRequest, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(closeResponse);
        Assert.Null(closeResponse.Error);

        var closeJson = JsonSerializer.Serialize(closeResponse.Result);
        var closeResult = JsonSerializer.Deserialize<JsonElement>(closeJson);

        Assert.True(closeResult.TryGetProperty("closed", out var closed));
        Assert.True(closed.GetBoolean());

        // Verify session is closed
        var session = await _sessionManager.GetSessionAsync(sessionId!, TestContext.Current.CancellationToken);
        Assert.Null(session);
    }

    /// <summary>The image named in the request has to reach the runtime; it used to be dropped on the way and the session opened.</summary>
    [Fact]
    public async Task SessionCreate_WithAnImageTheHostDoesNotAllow_ShouldReturnError()
    {
        await SkipIfDockerImagesUnavailableAsync();

        var response = await _router.ProcessRequestAsync(new JsonRpcRequest
        {
            Id = 1,
            Method = "session.create",
            Params = new { language = "python", dockerImage = "codebeaker-nodejs:latest" }
        }, CancellationToken.None);

        Assert.NotNull(response!.Error);
        Assert.Null(response.Result);
    }

    [Fact]
    public async Task SessionCreate_WithInvalidParams_ShouldReturnError()
    {
        // Arrange
        var request = new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 1,
            Method = "session.create",
            Params = new { } // Missing language
        };

        // Act
        var response = await _router.ProcessRequestAsync(request, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(response);
        Assert.NotNull(response.Error);
        Assert.Null(response.Result);
    }

    /// <summary>
    /// A misspelt setting or argument is said back, not silently dropped, wherever in the request it is.
    /// </summary>
    [Theory]
    [InlineData("session.create", """{"language":"python","memoryLimit":128}""", "memoryLimit")]
    [InlineData("session.create", """{"language":"python","security":{"executionPerMinute":5}}""", "executionPerMinute")]
    [InlineData("session.create", """{"language":"python","security":{"blockedPathPatterns":["("]}}""", "(")]
    [InlineData("session.execute", """{"sessionId":"s","command":{"type":"list_files","max_depth":1}}""", "max_depth")]
    public async Task ARequestTheServerDoesNotUnderstand_IsRefusedAsInvalidParams(string method, string parameters, string named)
    {
        var response = await _router.ProcessRequestAsync(
            new JsonRpcRequest { JsonRpc = "2.0", Id = 1, Method = method, Params = JsonSerializer.Deserialize<JsonElement>(parameters) },
            TestContext.Current.CancellationToken);

        Assert.Equal(-32602, response!.Error!.Code);
        Assert.Contains(named, response.Error.Data!.ToString());
    }

    [Fact]
    public async Task SessionExecute_WithInvalidSessionId_ShouldReturnError()
    {
        // Arrange
        var request = new JsonRpcRequest
        {
            JsonRpc = "2.0",
            Id = 1,
            Method = "session.execute",
            Params = new
            {
                sessionId = "non-existent-session",
                command = new
                {
                    type = "write_file",
                    path = "/workspace/test.txt",
                    content = "Test"
                }
            }
        };

        // Act
        var response = await _router.ProcessRequestAsync(request, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(response);
        Assert.NotNull(response.Error);
        Assert.Null(response.Result);
    }

    private Mock<IExecutionRuntime> CreateMockDockerRuntime()
    {
        var mock = new Mock<IExecutionRuntime>();
        mock.Setup(r => r.Name).Returns("docker");
        mock.Setup(r => r.Type).Returns(RuntimeType.Docker);
        mock.Setup(r => r.SupportedEnvironments).Returns(new[] { "python", "javascript", "go", "csharp" });
        mock.Setup(r => r.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

        mock.Setup(r => r.CreateEnvironmentAsync(It.IsAny<RuntimeConfig>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RuntimeConfig config, CancellationToken ct) =>
            {
                var mockEnv = new Mock<IExecutionEnvironment>();
                mockEnv.Setup(e => e.EnvironmentId).Returns(Guid.NewGuid().ToString("N"));
                mockEnv.Setup(e => e.RuntimeType).Returns(RuntimeType.Docker);
                mockEnv.Setup(e => e.State).Returns(EnvironmentState.Ready);
                mockEnv.Setup(e => e.ExecuteAsync(It.IsAny<Command>(), It.IsAny<CancellationToken>()))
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
}
