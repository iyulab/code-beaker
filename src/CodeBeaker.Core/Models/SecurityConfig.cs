using System.Text.Json.Serialization;

namespace CodeBeaker.Core.Models;

/// <summary>
/// What a session refuses, bounds and records. Whoever opens the session sets it, and every command
/// of the session goes through it.
/// </summary>
/// <remarks>
/// This is not what isolates a session: a shell command can do whatever the runtime lets it, and a
/// pattern is easily written around. The Docker runtime's container is the boundary; these settings
/// catch mistakes and runaway callers inside it.
/// </remarks>
public sealed class SecurityConfig
{
    /// <summary>
    /// Patterns for <see cref="BlockedCommandPatterns"/> that catch the usual ways to wreck a machine
    /// by mistake. Not used unless asked for: they also match harmless commands.
    /// </summary>
    public static IReadOnlyList<string> DestructiveCommandPatterns { get; } =
    [
        @"rm\s+-rf\s+\/",
        @"dd\s+if=",
        @"mkfs\.",
        @"\S+\s*\(\)\s*\{[^}]*\|[^}]*&[^}]*\}\s*;", // A fork bomb, whatever the function is called
        @"sudo\s+",
        @"su\s+",
    ];

    /// <summary>
    /// Write every command and every refusal to the log. Off by default: the entries hold the
    /// commands with their arguments, which can hold secrets.
    /// </summary>
    [JsonPropertyName("enableAuditLogging")]
    public bool EnableAuditLogging { get; set; }

    /// <summary>
    /// Longest code an <c>execute</c> command may hold (characters); <see langword="null"/> sets no limit
    /// </summary>
    [JsonPropertyName("maxCodeLength")]
    public int? MaxCodeLength { get; set; }

    /// <summary>
    /// How much of a command's output comes back (characters); <see langword="null"/> sets no limit.
    /// Longer output is cut and says so. A file read is refused instead: half of one is not the file.
    /// </summary>
    [JsonPropertyName("maxOutputLength")]
    public int? MaxOutputLength { get; set; }

    /// <summary>
    /// Extensions a file named in a command may have, such as ".py"; empty allows every one
    /// </summary>
    [JsonPropertyName("allowedFileExtensions")]
    public List<string> AllowedFileExtensions { get; set; } = [];

    /// <summary>
    /// Patterns (regex) of full paths no command may name, on top of <see cref="SandboxRestrictFilesystem"/>
    /// </summary>
    [JsonPropertyName("blockedPathPatterns")]
    public List<string> BlockedPathPatterns { get; set; } = [];

    /// <summary>
    /// Patterns (regex) that refuse a shell command, or code to run, that contains one
    /// </summary>
    [JsonPropertyName("blockedCommandPatterns")]
    public List<string> BlockedCommandPatterns { get; set; } = [];

    /// <summary>
    /// How many commands the session may run in all; <see langword="null"/> sets no limit
    /// </summary>
    [JsonPropertyName("maxExecutionsPerSession")]
    public int? MaxExecutionsPerSession { get; set; }

    /// <summary>
    /// How many commands the session may run in a minute; <see langword="null"/> sets no limit
    /// </summary>
    [JsonPropertyName("executionsPerMinute")]
    public int? ExecutionsPerMinute { get; set; }

    /// <summary>
    /// Sandbox: disable network access
    /// </summary>
    [JsonPropertyName("sandboxDisableNetwork")]
    public bool SandboxDisableNetwork { get; set; } = false; // Allow network by default for package installs

    /// <summary>
    /// Sandbox: restrict file system access to workspace only
    /// </summary>
    [JsonPropertyName("sandboxRestrictFilesystem")]
    public bool SandboxRestrictFilesystem { get; set; } = true;

    /// <summary>
    /// Sandbox: disable shell command execution
    /// </summary>
    [JsonPropertyName("sandboxDisableShellCommands")]
    public bool SandboxDisableShellCommands { get; set; } = false;
}
