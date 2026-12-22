using CodeBeaker.Commands.Models;

namespace CodeBeaker.Runtimes.Docker;

/// <summary>A service that sessions may start next to them (<see cref="StartServiceCommand"/>).</summary>
public sealed class DockerServiceOptions
{
    /// <summary>The image it runs, pulled on first use.</summary>
    public string Image { get; set; } = string.Empty;

    /// <summary>The environment of its container. It is never shown to the session.</summary>
    public Dictionary<string, string> Environment { get; set; } = [];

    /// <summary>
    /// How code in the session connects, given to it as it is: a connection string, for example. The host name
    /// is the name the service is offered under. Any password in it is known to the code in the session, so it
    /// must be one that is used nowhere else.
    /// </summary>
    public string? Connection { get; set; }

    /// <summary>
    /// A command that succeeds inside the service's container once it accepts connections. Without one, the
    /// service counts as ready as soon as its container runs.
    /// </summary>
    public string[] ReadyCommand { get; set; } = [];

    /// <summary>How long it may take to become ready, not counting the pull of its image.</summary>
    public TimeSpan StartTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>The memory its container may use. The limits of the session do not cover it.</summary>
    public long MemoryLimitMB { get; set; } = 2048;
}
