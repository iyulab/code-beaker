using System.Reflection;
using System.Text.Json.Serialization;
using CodeBeaker.Commands.Models;

namespace CodeBeaker.Runtimes;

/// <summary>
/// The command types a runtime can declare, read from the wire contract itself.
/// </summary>
internal static class CommandTypes
{
    /// <summary>Every type the contract declares.</summary>
    public static IReadOnlyList<string> All { get; } =
        [.. typeof(Command).GetCustomAttributes<JsonDerivedTypeAttribute>().Select(derived => (string)derived.TypeDiscriminator!)];

    /// <summary>Every type but the ones named.</summary>
    public static IReadOnlyList<string> AllExcept(params string[] unsupported) => [.. All.Except(unsupported)];

    public static CommandResult Unsupported(Command command, string runtime, IReadOnlyList<string> supported) =>
        CommandResult.Fail(
            $"The {runtime} runtime does not support the '{command.Type}' command. It supports: {string.Join(", ", supported)}");
}
