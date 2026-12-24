using CodeBeaker.Commands.Models;

namespace CodeBeaker.Commands.Interfaces;

/// <summary>
/// Command execution interface
/// </summary>
public interface ICommandExecutor
{
    /// <summary>
    /// Execute a single command
    /// </summary>
    Task<CommandResult> ExecuteAsync(Command command, string containerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Execute multiple commands in sequence
    /// </summary>
    Task<List<CommandResult>> ExecuteBatchAsync(IEnumerable<Command> commands, string containerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Unpacks a tar archive into a directory of the container, as the user its commands run as.
    /// </summary>
    /// <param name="archive">The archive, from its current position to its end. Its length has to be known.</param>
    Task<CommandResult> ImportArchiveAsync(Stream archive, string destination, string containerId, CancellationToken cancellationToken = default);
}
