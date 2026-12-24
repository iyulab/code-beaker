using System.Text.Json.Serialization;

namespace CodeBeaker.Commands.Models;

/// <summary>
/// Command to run source code in the session's workspace. Its result has the shape of a shell
/// command's (<see cref="ShellCommandOutput"/>): the exit code and both streams.
/// </summary>
/// <remarks>
/// Memory and CPU limits belong to the session (its resource limits), and packages are installed
/// by <see cref="InstallPackagesCommand"/>; neither is part of this command.
/// </remarks>
public sealed class ExecuteCodeCommand : Command
{
    public override string Type => "execute";

    /// <summary>
    /// Programming language; empty means the session's own.
    /// </summary>
    [JsonPropertyName("language")]
    public string Language { get; set; } = string.Empty;

    /// <summary>
    /// Source code to execute
    /// </summary>
    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    /// <summary>
    /// Seconds the code may run; <see langword="null"/> means five minutes on the runtimes that
    /// run on the host, and no limit in a Docker session.
    /// </summary>
    [JsonPropertyName("timeout")]
    public int? Timeout { get; set; }
}
