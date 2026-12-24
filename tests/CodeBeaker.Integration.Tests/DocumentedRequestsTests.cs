using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Models;
using CodeBeaker.JsonRpc;
using CodeBeaker.JsonRpc.Handlers;
using CodeBeaker.JsonRpc.Models;
using Moq;
using Xunit;

namespace CodeBeaker.Integration.Tests;

/// <summary>
/// Every request the README and the guides show is one the server takes: a reader copies them, and
/// a field the server does not know is refused.
/// </summary>
public sealed class DocumentedRequestsTests
{
    private static readonly JsonReaderOptions Lenient = new()
    {
        AllowMultipleValues = true,
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    [Theory]
    [InlineData("README.md", 2)]
    [InlineData("docs/USAGE.md", 25)]
    public async Task TheRequestsADocumentShows_AreTakenByTheServer(string document, int atLeast)
    {
        var sessions = new Mock<ISessionManager>();
        sessions
            .Setup(s => s.CreateSessionAsync(It.IsAny<SessionConfig>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Session());
        sessions
            .Setup(s => s.ExecuteInSessionAsync(It.IsAny<string>(), It.IsAny<Command>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CommandResult.Ok());
        var router = new JsonRpcRouter();
        router.RegisterHandler(new SessionCreateHandler(sessions.Object));
        router.RegisterHandler(new SessionExecuteHandler(sessions.Object));

        var requests = Requests(await File.ReadAllTextAsync(Path.Combine(Root(), document), TestContext.Current.CancellationToken)).ToList();
        var refused = new List<string>();
        foreach (var (method, parameters) in requests)
        {
            var response = await router.ProcessRequestAsync(
                new JsonRpcRequest { JsonRpc = "2.0", Id = 1, Method = method, Params = parameters },
                TestContext.Current.CancellationToken);
            if (response!.Error is { } error)
            {
                refused.Add($"{method} {parameters}: {error.Data}");
            }
        }

        Assert.Empty(refused);
        Assert.True(requests.Count >= atLeast, $"Only {requests.Count} requests were found in {document}.");
    }

    /// <summary>
    /// The JSON of the fenced blocks that is a request, or the part of one that a section is about: a
    /// command, or the settings of a session. Blocks of JavaScript code hold no JSON and are passed over.
    /// </summary>
    private static IEnumerable<(string Method, JsonElement Parameters)> Requests(string document)
    {
        foreach (System.Text.RegularExpressions.Match block in Regex.Matches(document, "^```(?:json|javascript)\r?\n(.*?)^```", RegexOptions.Singleline | RegexOptions.Multiline))
        {
            foreach (var value in Values(block.Groups[1].Value).Where(value => value.ValueKind == JsonValueKind.Object))
            {
                if (value.TryGetProperty("method", out var method))
                {
                    if (method.GetString() is "session.create" or "session.execute")
                    {
                        yield return (method.GetString()!, value.GetProperty("params"));
                    }
                }
                else if (value.TryGetProperty("type", out _))
                {
                    yield return ("session.execute", JsonSerializer.SerializeToElement(new { sessionId = "s", command = value }));
                }
                else if (value.TryGetProperty("language", out _))
                {
                    yield return ("session.create", value);
                }
            }
        }
    }

    private static List<JsonElement> Values(string text)
    {
        var values = new List<JsonElement>();
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), Lenient);
        try
        {
            while (reader.Read())
            {
                values.Add(JsonElement.ParseValue(ref reader));
            }
        }
        catch (JsonException) when (values.Count == 0)
        {
            // Not JSON but code.
        }

        return values;
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "README.md")) || !Directory.Exists(Path.Combine(directory.FullName, "docs")))
        {
            directory = directory.Parent;
        }

        return directory.FullName;
    }
}
