using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Models;
using CodeBeaker.Core.Sessions;
using CodeBeaker.Integration.Tests.TestHelpers;
using Docker.DotNet;
using Xunit;

namespace CodeBeaker.Integration.Tests;

/// <summary>
/// 세션 설정이 실제 컨테이너의 HostConfig 로 반영되는지 살아있는 데몬에 대고 확인한다.
///
/// 단위 테스트(<c>DockerRuntimeHostConfigTests</c>)는 설정 → HostConfig 매핑까지만 본다.
/// 그 HostConfig 가 데몬에 도달해 컨테이너에 실제로 적용됐는지는 별개의 사실이며,
/// 격리 수준(네트워크)과 자원 상한(메모리)은 둘 다 소비자가 의존하는 계약이라
/// 매핑이 맞다는 것만으로 충족됐다고 볼 수 없다.
/// </summary>
public sealed class DockerHostConfigLiveTests : IDisposable
{
    private readonly SessionManager _sessionManager;
    private readonly DockerClient _docker = new DockerClientBuilder().Build();

    public DockerHostConfigLiveTests()
    {
        var runtimes = new List<IExecutionRuntime>
        {
            DockerTestHelper.CreateRuntime()
        };
        _sessionManager = new SessionManager(
            new CodeBeaker.Core.Storage.InMemorySessionStore(), runtimes);
    }

    private static async Task SkipIfDockerUnavailableAsync()
    {
        var reason = await DockerTestHelper.GetSkipReasonAsync();
        Assert.SkipWhen(reason is not null, reason ?? string.Empty);
    }

    private async Task<T> WithSessionAsync<T>(
        SessionConfig config, Func<string, Task<T>> inspect)
    {
        var session = await _sessionManager.CreateSessionAsync(config);
        try
        {
            Assert.NotEmpty(session.EnvironmentId);
            return await inspect(session.EnvironmentId);
        }
        finally
        {
            await _sessionManager.CloseSessionAsync(session.SessionId);
        }
    }

    [Fact]
    public async Task DefaultSecurity_ContainerActuallyJoinsBridgeNetwork()
    {
        await SkipIfDockerUnavailableAsync();

        var networkMode = await WithSessionAsync(
            new SessionConfig { Language = "python", RuntimeType = RuntimeType.Docker },
            async containerId =>
            {
                var inspect = await _docker.Containers.InspectContainerAsync(containerId);
                Assert.NotNull(inspect.HostConfig);
                return inspect.HostConfig.NetworkMode;
            });

        Assert.Equal("bridge", networkMode);
    }

    [Fact]
    public async Task ByDefault_ProcessesHaveNoPrivileges_AndTheirNumberIsBounded()
    {
        await SkipIfDockerUnavailableAsync();
        var session = await _sessionManager.CreateSessionAsync(new SessionConfig { Language = "python", RuntimeType = RuntimeType.Docker }, TestContext.Current.CancellationToken);
        try
        {
            var result = await _sessionManager.ExecuteInSessionAsync(session.SessionId, new ExecuteShellCommand
            {
                CommandName = "sh",
                Args = ["-c", "grep -E '^(CapBnd|NoNewPrivs)' /proc/self/status | tr -d ' \\t'; cat /sys/fs/cgroup/pids.max"]
            }, TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.Error);
            Assert.Equal(["CapBnd:0000000000000000", "NoNewPrivs:1", "4096"], Assert.IsType<ShellCommandOutput>(result.Result).Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        }
        finally
        {
            await _sessionManager.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task NetworkDisabled_ContainerActuallyHasNoNetwork()
    {
        await SkipIfDockerUnavailableAsync();

        var config = new SessionConfig
        {
            Language = "python",
            RuntimeType = RuntimeType.Docker,
            Security = new SecurityConfig { SandboxDisableNetwork = true }
        };

        var networkMode = await WithSessionAsync(config, async containerId =>
        {
            var inspect = await _docker.Containers.InspectContainerAsync(containerId);
            Assert.NotNull(inspect.HostConfig);
            return inspect.HostConfig.NetworkMode;
        });

        Assert.Equal("none", networkMode);
    }

    [Fact]
    public async Task MemoryLimit_ReachesTheContainerAsBytes()
    {
        await SkipIfDockerUnavailableAsync();

        const long limitMb = 256;
        var config = new SessionConfig
        {
            Language = "python",
            RuntimeType = RuntimeType.Docker,
            MemoryLimitMB = limitMb
        };

        var memory = await WithSessionAsync(config, async containerId =>
        {
            var inspect = await _docker.Containers.InspectContainerAsync(containerId);
            Assert.NotNull(inspect.HostConfig);
            return inspect.HostConfig.Memory;
        });

        Assert.Equal(limitMb * 1024 * 1024, memory);
    }

    public void Dispose()
    {
        _docker.Dispose();
    }
}
