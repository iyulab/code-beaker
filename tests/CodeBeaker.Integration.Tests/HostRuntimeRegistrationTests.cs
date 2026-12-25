using CodeBeaker.Core.Interfaces;
using CodeBeaker.Integration.Tests.TestHelpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBeaker.Integration.Tests;

/// <summary>
/// Which runtimes the API server offers: whoever reaches it may name any of them.
/// </summary>
public sealed class HostRuntimeRegistrationTests
{
    [Fact]
    public void Server_OffersNoRuntimeOnItsHost_UnlessConfigured()
    {
        using var server = new ApiTestFixture();

        var runtime = Assert.Single(server.Services.GetServices<IExecutionRuntime>());

        Assert.Equal(RuntimeIsolation.Container, runtime.GetCapabilities().Isolation);
    }

    [Fact]
    public void Server_OffersRuntimesOnItsHost_WhenConfigured()
    {
        using var server = new ApiTestFixture();
        using var configured = server.WithWebHostBuilder(builder => builder.UseSetting("Runtimes:AllowHost", "true"));

        var types = configured.Services.GetServices<IExecutionRuntime>().Select(r => r.Type);

        Assert.Equal([RuntimeType.Docker, RuntimeType.Deno, RuntimeType.Bun, RuntimeType.NodeJs, RuntimeType.Python], types);
    }
}
