using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using CodeBeaker.Integration.Tests.TestHelpers;
using Xunit;

namespace CodeBeaker.Integration.Tests;

public sealed class WebSocketMessageTests(ApiTestFixture server) : IClassFixture<ApiTestFixture>
{
    /// <summary>
    /// A request longer than the server's buffer arrives in pieces that end anywhere, inside a
    /// character too. The server names the method it does not know, which shows what it read.
    /// </summary>
    [Fact]
    public async Task ALongRequest_IsReadWithEveryCharacter()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var method = "a" + string.Concat(Enumerable.Repeat("한글🙂", 2_000));
        using var socket = await server.Server.CreateWebSocketClient()
            .ConnectAsync(new Uri(server.Server.BaseAddress, "/ws/jsonrpc"), cancellation);

        await socket.SendAsync(
            Encoding.UTF8.GetBytes($$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}"}"""),
            WebSocketMessageType.Text, endOfMessage: true, cancellation);

        using var response = new MemoryStream();
        var buffer = new byte[4096];
        ValueWebSocketReceiveResult piece;
        do
        {
            piece = await socket.ReceiveAsync(buffer.AsMemory(), cancellation);
            response.Write(buffer, 0, piece.Count);
        }
        while (!piece.EndOfMessage);

        var error = JsonDocument.Parse(response.ToArray()).RootElement.GetProperty("error");
        Assert.True(method == error.GetProperty("data").GetString(), "The request was read changed.");
    }
}
