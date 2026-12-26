using System.Text.Json;
using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Models;
using CodeBeaker.Core.Sessions;
using CodeBeaker.Core.Storage;
using FluentAssertions;
using Moq;
using Xunit;

namespace CodeBeaker.Core.Tests.Sessions;

/// <summary>
/// The security settings a session was opened with bind every command of that session, whichever
/// instance runs it.
/// </summary>
public sealed class SessionSecurityInForceTests
{
    private static readonly ExecuteShellCommand Echo = new() { CommandName = "echo", Args = ["hello"] };

    private static Mock<IExecutionEnvironment> Environment()
    {
        var environment = new Mock<IExecutionEnvironment>();
        environment.Setup(e => e.EnvironmentId).Returns("container-1");
        environment.Setup(e => e.RuntimeType).Returns(RuntimeType.Docker);
        environment.Setup(e => e.State).Returns(EnvironmentState.Ready);
        environment
            .Setup(e => e.ExecuteAsync(It.IsAny<Command>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CommandResult.Ok(new { }, 1));
        return environment;
    }

    private static SessionManager Manager(ISessionStore store, Mock<IExecutionEnvironment> environment)
    {
        var runtime = new Mock<IExecutionRuntime>();
        runtime.Setup(r => r.Type).Returns(RuntimeType.Docker);
        runtime.Setup(r => r.SupportedEnvironments).Returns(["python"]);
        runtime.Setup(r => r.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        runtime
            .Setup(r => r.CreateEnvironmentAsync(It.IsAny<RuntimeConfig>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(environment.Object);
        runtime.As<IReconnectableRuntime>()
            .Setup(r => r.ReconnectEnvironmentAsync("container-1", It.IsAny<RuntimeConfig>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(environment.Object);
        return new SessionManager(store, [runtime.Object]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ACommandTimeLimitThatLetsNothingRun_IsRefused(int seconds)
    {
        var manager = Manager(new InMemorySessionStore(), Environment());
        var config = Config(new());
        config.CommandTimeoutSeconds = seconds;

        await manager.Invoking(m => m.CreateSessionAsync(config, Cancellation)).Should().ThrowAsync<ArgumentException>();
    }

    private static SessionConfig Config(SecurityConfig security) =>
        new() { Language = "python", RuntimeType = RuntimeType.Docker, Security = security };

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ARefusedCommand_NeverReachesTheRuntime()
    {
        var environment = Environment();
        var manager = Manager(new InMemorySessionStore(), environment);
        var session = await manager.CreateSessionAsync(Config(new() { BlockedCommandPatterns = ["hello"] }), Cancellation);

        var result = await manager.ExecuteInSessionAsync(session.SessionId, Echo, Cancellation);

        result.Success.Should().BeFalse();
        environment.Verify(e => e.ExecuteAsync(It.IsAny<Command>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnArchive_GoesWhereCommandsMayWrite()
    {
        var environment = Environment();
        environment
            .Setup(e => e.ImportArchiveAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CommandResult.Ok());
        var manager = Manager(new InMemorySessionStore(), environment);
        var session = await manager.CreateSessionAsync(Config(new()), Cancellation);

        (await manager.ImportArchiveAsync(session.SessionId, new MemoryStream(), "/etc", Cancellation)).Success.Should().BeFalse();
        (await manager.ImportArchiveAsync(session.SessionId, new MemoryStream(), "/workspace/in", Cancellation)).Success.Should().BeTrue();

        environment.Verify(e => e.ImportArchiveAsync(It.IsAny<Stream>(), "/workspace/in", It.IsAny<CancellationToken>()), Times.Once);
        environment.Verify(e => e.ImportArchiveAsync(It.IsAny<Stream>(), "/etc", It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ASessionThatAsksForNothing_IsNotHeldBack()
    {
        var manager = Manager(new InMemorySessionStore(), Environment());
        var session = await manager.CreateSessionAsync(Config(new()), Cancellation);

        for (var i = 0; i < 100; i++)
        {
            (await manager.ExecuteInSessionAsync(session.SessionId, Echo, Cancellation)).Success.Should().BeTrue();
        }
    }

    [Fact]
    public async Task TheExecutionsOfASession_AreCountedAcrossItsLife()
    {
        var manager = Manager(new InMemorySessionStore(), Environment());
        var session = await manager.CreateSessionAsync(Config(new() { MaxExecutionsPerSession = 2 }), Cancellation);

        var succeeded = new List<bool>();
        for (var i = 0; i < 3; i++)
        {
            succeeded.Add((await manager.ExecuteInSessionAsync(session.SessionId, Echo, Cancellation)).Success);
        }

        succeeded.Should().Equal(true, true, false);
    }

    [Fact]
    public async Task AnotherInstance_KeepsTheSettingsOfTheSessionItTakesOver()
    {
        var store = new InMemorySessionStore();
        var environment = Environment();
        var session = await Manager(store, environment)
            .CreateSessionAsync(Config(new() { BlockedCommandPatterns = ["hello"] }), Cancellation);

        var result = await Manager(store, environment).ExecuteInSessionAsync(session.SessionId, Echo, Cancellation);

        result.Success.Should().BeFalse();
        environment.Verify(e => e.ExecuteAsync(It.IsAny<Command>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void TheSettings_SurviveBeingStoredAsJson()
    {
        var security = new SecurityConfig
        {
            EnableAuditLogging = true,
            MaxCodeLength = 1,
            MaxOutputLength = 2,
            AllowedFileExtensions = [".py"],
            BlockedPathPatterns = ["secret"],
            BlockedCommandPatterns = ["hello"],
            MaxExecutionsPerSession = 3,
            ExecutionsPerMinute = 4,
            SandboxDisableNetwork = true,
            SandboxRestrictFilesystem = false,
            SandboxDisableShellCommands = true,
        };
        var stored = JsonSerializer.Serialize(
            SessionMapper.ToSessionData(new Session { SessionId = "s", Config = Config(security) }));

        var loaded = SessionMapper.FromSessionData(JsonSerializer.Deserialize<SessionData>(stored)!);

        loaded.Config.Security.Should().BeEquivalentTo(security);
    }

    [Fact]
    public async Task SettingsThatCannotBeApplied_RefuseTheSession()
    {
        var manager = Manager(new InMemorySessionStore(), Environment());

        foreach (var security in new SecurityConfig[] { new() { BlockedCommandPatterns = ["("] }, new() { MaxOutputLength = -1 } })
        {
            var create = () => manager.CreateSessionAsync(Config(security), Cancellation);
            await create.Should().ThrowAsync<ArgumentException>();
        }
    }

    [Fact]
    public async Task AFileLongerThanTheOutputLimit_IsRefusedNotCut()
    {
        var environment = Environment();
        environment
            .Setup(e => e.ExecuteAsync(It.IsAny<ReadFileCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CommandResult.Ok(new ReadFileOutput("/workspace/a.txt", "12345"), 1));
        var manager = Manager(new InMemorySessionStore(), environment);
        var read = new ReadFileCommand { Path = "/workspace/a.txt" };

        var fits = await manager.CreateSessionAsync(Config(new() { MaxOutputLength = 5 }), Cancellation);
        var tooLong = await manager.CreateSessionAsync(Config(new() { MaxOutputLength = 4 }), Cancellation);

        (await manager.ExecuteInSessionAsync(fits.SessionId, read, Cancellation)).Success.Should().BeTrue();
        var refused = await manager.ExecuteInSessionAsync(tooLong.SessionId, read, Cancellation);
        refused.Success.Should().BeFalse();
        refused.Result.Should().BeNull();
    }

    /// <summary>The caller gave up: that is not a result of the command.</summary>
    [Fact]
    public async Task ACancelledCommand_ReachesTheCallerAsACancellation()
    {
        var environment = Environment();
        environment
            .Setup(e => e.ExecuteAsync(It.IsAny<Command>(), It.IsAny<CancellationToken>()))
            .Returns(async (Command _, CancellationToken cancellation) =>
            {
                await Task.Delay(Timeout.Infinite, cancellation);
                return CommandResult.Ok();
            });
        var manager = Manager(new InMemorySessionStore(), environment);
        var session = await manager.CreateSessionAsync(Config(new()), Cancellation);
        using var givingUp = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var execute = () => manager.ExecuteInSessionAsync(session.SessionId, Echo, givingUp.Token);

        await execute.Should().ThrowAsync<OperationCanceledException>();
    }
}
