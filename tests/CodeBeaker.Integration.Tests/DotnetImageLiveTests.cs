using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Models;
using CodeBeaker.Core.Sessions;
using CodeBeaker.Core.Storage;
using CodeBeaker.Integration.Tests.TestHelpers;
using Xunit;

namespace CodeBeaker.Integration.Tests;

public sealed class DotnetImageLiveTests
{
    /// <summary>A build of a .NET project with a web front end calls npm, as the user the session runs as.</summary>
    [Fact]
    public async Task ADotnetSession_RunsAnNpmScript()
    {
        var reason = await DockerTestHelper.GetSkipReasonAsync();
        Assert.SkipWhen(reason is not null, reason ?? string.Empty);

        var sessions = new SessionManager(new InMemorySessionStore(), new List<IExecutionRuntime> { DockerTestHelper.CreateRuntime() });
        var session = await sessions.CreateSessionAsync(new SessionConfig { Language = "csharp" }, TestContext.Current.CancellationToken);
        try
        {
            var result = await sessions.ExecuteInSessionAsync(session.SessionId, new ExecuteShellCommand
            {
                CommandName = "sh",
                Args = ["-c", """echo '{"scripts":{"build":"node -p 6*7"}}' > package.json && npm run -s build && command -v pnpm yarn"""],
            }, TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.Error);
            Assert.StartsWith("42\n", Assert.IsType<ShellCommandOutput>(result.Result).Stdout);
        }
        finally
        {
            await sessions.CloseSessionAsync(session.SessionId, TestContext.Current.CancellationToken);
        }
    }
}
