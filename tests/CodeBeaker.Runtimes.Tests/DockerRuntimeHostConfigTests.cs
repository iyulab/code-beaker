using CodeBeaker.Core.Interfaces;
using CodeBeaker.Runtimes.Docker;
using Xunit;

namespace CodeBeaker.Runtimes.Tests;

/// <summary>
/// DockerEnvironment 가 컨테이너에 적용하는 HostConfig 단위 테스트.
/// 네트워크 개방 여부가 PermissionSettings.AllowNet 을 실제로 따르는지 고정한다
/// (이전에는 광고된 SupportsNetworkAccess 와 무관하게 항상 차단돼 있었다).
/// </summary>
public sealed class DockerRuntimeHostConfigTests
{
    [Fact]
    public void BuildHostConfig_ShouldEnableNetwork_WhenAllowNetIsTrue()
    {
        var permissions = new PermissionSettings { AllowNet = true };

        var hostConfig = DockerEnvironment.BuildHostConfig(null, permissions, new DockerRuntimeOptions());

        Assert.Equal("bridge", hostConfig.NetworkMode);
    }

    [Fact]
    public void BuildHostConfig_ShouldDisableNetwork_WhenAllowNetIsFalse()
    {
        var permissions = new PermissionSettings { AllowNet = false };

        var hostConfig = DockerEnvironment.BuildHostConfig(null, permissions, new DockerRuntimeOptions());

        Assert.Equal("none", hostConfig.NetworkMode);
    }

    [Fact]
    public void BuildHostConfig_ShouldDisableNetwork_WhenPermissionsAreNotSupplied()
    {
        // 권한을 표명하지 않은 호출자에게는 격리를 유지한다(fail-safe).
        var hostConfig = DockerEnvironment.BuildHostConfig(null, null, new DockerRuntimeOptions());

        Assert.Equal("none", hostConfig.NetworkMode);
    }

    [Fact]
    public void BuildHostConfig_ShouldApplyDefaultResourceLimits_WhenLimitsAreNotSupplied()
    {
        var hostConfig = DockerEnvironment.BuildHostConfig(null, null, new DockerRuntimeOptions());

        Assert.Equal(2048L * 1024 * 1024, hostConfig.Memory);
        Assert.False(hostConfig.AutoRemove);
    }

    [Theory]
    [InlineData(null, 2048L)]
    [InlineData(100L, 100L)]
    public void BuildHostConfig_BoundsMemory_ForASessionThatOnlySetsOtherLimits(long? asked, long megabytes)
    {
        var limits = new ResourceLimits { MemoryLimitMB = asked, CpuShares = 512 };

        Assert.Equal(megabytes * 1024 * 1024, DockerEnvironment.BuildHostConfig(limits, null, new DockerRuntimeOptions()).Memory);
    }

    [Fact]
    public void BuildHostConfig_ShouldMapExplicitResourceLimits()
    {
        var limits = new ResourceLimits
        {
            MemoryLimitBytes = 256L * 1024 * 1024,
            CpuShares = 512,
            MaxProcesses = 64
        };

        var hostConfig = DockerEnvironment.BuildHostConfig(limits, new PermissionSettings { AllowNet = true }, new DockerRuntimeOptions());

        Assert.Equal(256L * 1024 * 1024, hostConfig.Memory);
        Assert.Equal(512L, hostConfig.CPUShares);
        Assert.Equal(64L, hostConfig.PidsLimit);
        Assert.Equal("bridge", hostConfig.NetworkMode);
    }

    [Fact]
    public void BuildHostConfig_ByDefault_LeavesNoPrivilegesAndBoundsProcesses()
    {
        var hostConfig = DockerEnvironment.BuildHostConfig(new ResourceLimits(), null, new DockerRuntimeOptions());

        Assert.Equal(["ALL"], hostConfig.CapDrop);
        Assert.Empty(hostConfig.CapAdd ?? []);
        Assert.Equal(["no-new-privileges"], hostConfig.SecurityOpt);
        Assert.Equal(4096L, hostConfig.PidsLimit);
    }

    [Fact]
    public void BuildHostConfig_GivesBackWhatTheHostAllows()
    {
        var options = new DockerRuntimeOptions { KeepCapabilities = ["CHOWN"], AllowPrivilegeEscalation = true, DefaultMaxProcesses = null, DefaultMemoryLimitMB = null };

        var hostConfig = DockerEnvironment.BuildHostConfig(null, null, options);

        Assert.Equal(["CHOWN"], hostConfig.CapAdd);
        Assert.Empty(hostConfig.SecurityOpt ?? []);
        Assert.Null(hostConfig.PidsLimit);
        Assert.Equal(0L, hostConfig.Memory);
    }
}
