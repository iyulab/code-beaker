using System.Text.Json.Serialization;

namespace CodeBeaker.Commands.Models;

/// <summary>
/// Command to start a service next to the session — a database the code in it needs, for example — and
/// wait until it is ready. The session names one of the services its host offers; what runs under that
/// name is the host's choice. Starting a service that already runs returns it again.
/// </summary>
/// <remarks>
/// The service is reachable from the session only, and is removed with it. Its
/// <see cref="CommandResult.Result"/> is a <see cref="StartedService"/>. Only the Docker runtime runs services.
/// </remarks>
public sealed class StartServiceCommand : Command
{
    public override string Type => "start_service";

    /// <summary>
    /// The name the host offers the service under
    /// </summary>
    [JsonPropertyName("service")]
    public string Service { get; set; } = string.Empty;
}

/// <summary>A service that is ready for the session that started it.</summary>
/// <param name="Host">The host name it answers to inside the session.</param>
/// <param name="Connection">How to connect, as the host describes it: a connection string, for example.</param>
public sealed record StartedService(
    [property: JsonPropertyName("host")] string Host,
    [property: JsonPropertyName("connection")] string? Connection);
