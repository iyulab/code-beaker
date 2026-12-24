using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Models;
using CodeBeaker.Core.Sessions;
using CodeBeaker.Core.Storage;
using CodeBeaker.Integration.Tests.TestHelpers;
using CodeBeaker.Runtimes.Docker;
using Docker.DotNet;
using Docker.DotNet.Models;
using Xunit;

namespace CodeBeaker.Integration.Tests;

/// <summary>
/// A service started next to a session, on a live daemon: reachable from that session, from nowhere else,
/// and gone with it.
/// </summary>
public sealed class DockerServicesLiveTests : IDisposable
{
    private const string CanConnect = "import socket; socket.create_connection(('cache', 6379), 3)";
    private const string CanConnectOutside = "import socket; socket.create_connection(('1.1.1.1', 443), 3)";

    private readonly DockerClient _docker = new DockerClientBuilder().Build();
    private readonly DockerRuntimeOptions _options = DockerTestHelper.LocalImages;
    private readonly SessionManager _sessions;

    public DockerServicesLiveTests()
    {
        _options.Services["cache"] = new DockerServiceOptions
        {
            Image = "redis:7-alpine",
            Connection = "cache:6379",
            ReadyCommand = ["redis-cli", "ping"],
        };
        _sessions = new SessionManager(new InMemorySessionStore(), [new DockerRuntime(_options)]);
    }

    public void Dispose() => _docker.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AService_IsReachableFromItsSessionAndRemovedWithIt(bool networkDisabled)
    {
        var session = await OpenAsync(networkDisabled);
        try
        {
            var started = await StartAsync(session, "Cache");
            Assert.True(started.Success, started.Error);
            Assert.Equal(new StartedService("cache", "cache:6379"), started.Result);

            Assert.True((await PythonAsync(session, CanConnect)).Success);
            var service = Assert.Single(await ServicesOfAsync(session));

            // Again: the same one, not a second.
            Assert.True((await StartAsync(session, "cache")).Success);
            Assert.Equal(service.ID, Assert.Single(await ServicesOfAsync(session)).ID);
        }
        finally
        {
            await _sessions.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
        }

        Assert.Empty(await ServicesOfAsync(session));
        Assert.Empty(await _docker.Networks.ListNetworksAsync(new() { Filters = Of(session) }, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A session without network access must not gain any by starting a service, and the service itself is an
    /// image somebody else built.
    /// </summary>
    [Fact]
    public async Task TheNetworkOfTheServices_LeadsNowhere()
    {
        var session = await OpenAsync(networkDisabled: true);
        try
        {
            Assert.True((await StartAsync(session, "cache")).Success);

            Assert.False((await PythonAsync(session, CanConnectOutside)).Success);
            // No address of the host on it either, so none of the ports the host listens on.
            var routes = await ShellAsync(session, "cat", "/proc/net/route");
            Assert.DoesNotContain(
                routes.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1),
                route => route.Split('\t')[1] == "00000000");
            var network = Assert.Single(await _docker.Networks.ListNetworksAsync(new() { Filters = Of(session) }, TestContext.Current.CancellationToken));
            Assert.True(network.Internal);
            Assert.NotNull(network.Options);
            Assert.Equal("true", network.Options["com.docker.network.bridge.inhibit_ipv4"]);
            var service = await _docker.Containers.InspectContainerAsync(Assert.Single(await ServicesOfAsync(session)).ID, TestContext.Current.CancellationToken);
            Assert.Equal([network.Name], service.NetworkSettings?.Networks?.Keys);
        }
        finally
        {
            await _sessions.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task AServiceTheHostDoesNotOffer_IsRefusedWithTheOnesItDoes()
    {
        var session = await OpenAsync(networkDisabled: true);
        try
        {
            var refused = await StartAsync(session, "redis:7-alpine");

            Assert.False(refused.Success);
            Assert.Contains("Offered: cache.", refused.Error);
        }
        finally
        {
            await _sessions.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData("stops", "it stopped by itself")]
    [InlineData("hangs", "it was not ready within 2 seconds")]
    public async Task AServiceThatDoesNotStart_SaysWhyAndIsNotLeftBehind(string name, string reason)
    {
        _options.Services["stops"] = new DockerServiceOptions { Image = "redis:7-alpine", ReadyCommand = ["sh", "-c", "kill 1; false"] };
        _options.Services["hangs"] = new DockerServiceOptions
        {
            Image = "redis:7-alpine",
            ReadyCommand = ["false"],
            StartTimeout = TimeSpan.FromSeconds(2),
        };

        var session = await OpenAsync(networkDisabled: true);
        try
        {
            var failed = await StartAsync(session, name);

            Assert.False(failed.Success);
            Assert.Contains(reason, failed.Error);
            Assert.Contains("Redis", failed.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await ServicesOfAsync(session));

            // The session itself is still usable.
            Assert.True((await PythonAsync(session, "pass")).Success);
        }
        finally
        {
            await _sessions.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
        }
    }

    private async Task<Session> OpenAsync(bool networkDisabled)
    {
        var reason = await DockerTestHelper.GetSkipReasonAsync();
        Assert.SkipWhen(reason is not null, reason ?? string.Empty);
        return await _sessions.CreateSessionAsync(new SessionConfig
        {
            Language = "python",
            RuntimeType = RuntimeType.Docker,
            Security = new SecurityConfig { SandboxDisableNetwork = networkDisabled },
        });
    }

    private Task<CommandResult> StartAsync(Session session, string service) =>
        _sessions.ExecuteInSessionAsync(session.SessionId, new StartServiceCommand { Service = service });

    private Task<CommandResult> PythonAsync(Session session, string code) =>
        _sessions.ExecuteInSessionAsync(session.SessionId, new ExecuteShellCommand { CommandName = "python3", Args = ["-c", code] });

    private async Task<ShellCommandOutput> ShellAsync(Session session, string command, params string[] args) =>
        Assert.IsType<ShellCommandOutput>((await _sessions.ExecuteInSessionAsync(
            session.SessionId, new ExecuteShellCommand { CommandName = command, Args = [.. args] })).Result);

    private Task<IList<ContainerListResponse>> ServicesOfAsync(Session session) =>
        _docker.Containers.ListContainersAsync(new() { All = true, Filters = Of(session) });

    private static Dictionary<string, IDictionary<string, bool>> Of(Session session) => new()
    {
        ["label"] = new Dictionary<string, bool> { [$"codebeaker.sandbox={session.EnvironmentId}"] = true },
    };
}
