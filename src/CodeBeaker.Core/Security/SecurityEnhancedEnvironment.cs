using CodeBeaker.Commands.Models;
using CodeBeaker.Commands.Utilities;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Models;
using Microsoft.Extensions.Logging;

namespace CodeBeaker.Core.Security;

/// <summary>
/// Holds a session's commands to its <see cref="SecurityConfig"/>: checks them before they reach the
/// environment, bounds what comes back and records both.
/// </summary>
public sealed class SecurityEnhancedEnvironment : IExecutionEnvironment, IResourceMonitor
{
    private readonly IExecutionEnvironment _inner;
    private readonly SecurityConfig _security;
    private readonly RateLimiter _rateLimiter;
    private readonly AuditLogger _auditLogger;
    private readonly ILogger<SecurityEnhancedEnvironment> _logger;
    private readonly string _workspaceDirectory;
    private readonly string? _userId;
    private readonly string? _sessionId;

    public string EnvironmentId => _inner.EnvironmentId;
    public RuntimeType RuntimeType => _inner.RuntimeType;
    public EnvironmentState State => _inner.State;
    public IReadOnlyList<string> SupportedCommands => _inner.SupportedCommands;

    public SecurityEnhancedEnvironment(
        IExecutionEnvironment inner,
        SecurityConfig security,
        RateLimiter rateLimiter,
        AuditLogger auditLogger,
        ILogger<SecurityEnhancedEnvironment> logger,
        string workspaceDirectory,
        string? userId = null,
        string? sessionId = null)
    {
        _inner = inner;
        _security = security;
        _rateLimiter = rateLimiter;
        _auditLogger = auditLogger;
        _logger = logger;
        _workspaceDirectory = workspaceDirectory;
        _userId = userId;
        _sessionId = sessionId;
    }

    public Task<CommandResult> ExecuteAsync(Command command, CancellationToken cancellationToken = default) =>
        GuardAsync(
            () => ValidateCommand(command),
            () => _inner.ExecuteAsync(command, cancellationToken),
            (sessionId, result) => LogCommandExecution(sessionId, command, result),
            cancellationToken);

    public Task<CommandResult> ImportArchiveAsync(Stream archive, string destination, CancellationToken cancellationToken = default) =>
        GuardAsync(
            () => InputValidator.ValidateFilePath(destination, _workspaceDirectory, _security),
            () => _inner.ImportArchiveAsync(archive, destination, cancellationToken),
            (sessionId, result) => _auditLogger.LogFileOperation(
                sessionId, _userId, AuditEventType.FileWrite, destination, result.Success, result.Error),
            cancellationToken);

    private async Task<CommandResult> GuardAsync(
        Func<ValidationResult> validate,
        Func<Task<CommandResult>> run,
        Action<string, CommandResult> record,
        CancellationToken cancellationToken)
    {
        var sessionId = _sessionId ?? EnvironmentId;

        // 1. Rate Limiting Check
        if (_security.ExecutionsPerMinute is not null)
        {
            var rateLimitResult = _rateLimiter.CheckRateLimit(sessionId, _userId);
            if (!rateLimitResult.Allowed)
            {
                _logger.LogWarning("Rate limit exceeded for session {SessionId}", sessionId);

                return new CommandResult
                {
                    Success = false,
                    Error = $"{rateLimitResult.DenyReason}. Retry in {rateLimitResult.SecondsUntilReset} seconds."
                };
            }
        }

        // 2. Input Validation
        var validationResult = validate();
        if (!validationResult.IsValid)
        {
            _logger.LogWarning("Input validation failed for session {SessionId}: {Error}",
                sessionId, validationResult.ErrorMessage);

            _auditLogger.LogSecurityViolation(sessionId, _userId,
                "Input Validation Failure", validationResult.ErrorMessage ?? "Unknown validation error");

            return new CommandResult
            {
                Success = false,
                Error = validationResult.ErrorMessage
            };
        }

        // 3. Execute Command
        var startTime = DateTime.UtcNow;
        CommandResult result;

        try
        {
            result = await run();

            if (result.Result is ReadFileOutput read && read.Content.Length > _security.MaxOutputLength)
            {
                result = CommandResult.Fail(
                    $"File '{read.Path}' has {read.Content.Length} characters, more than the session returns ({_security.MaxOutputLength}).",
                    result.DurationMs);
            }

            // 4. Sanitize Output
            // Applied whether or not the command succeeded: the limit bounds how much output a
            // command can make the server hold and return, and a failed shell command carries
            // its full output (and its stderr as the error) just as a successful one does.
            result.Result = result.Result switch
            {
                string resultStr => InputValidator.SanitizeOutput(resultStr, _security),
                ShellCommandOutput shell => shell with
                {
                    Stdout = InputValidator.SanitizeOutput(shell.Stdout, _security),
                    Stderr = InputValidator.SanitizeOutput(shell.Stderr, _security),
                },
                var other => other,
            };

            if (!string.IsNullOrEmpty(result.Error))
            {
                result.Error = InputValidator.SanitizeOutput(result.Error, _security);
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Command execution failed for session {SessionId}", sessionId);

            result = new CommandResult
            {
                Success = false,
                Error = ex.Message,
                DurationMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds
            };
        }

        // 5. Audit Logging
        if (_security.EnableAuditLogging)
        {
            record(sessionId, result);
        }

        return result;
    }

    private ValidationResult ValidateCommand(Command command)
    {
        return command switch
        {
            ExecuteCodeCommand code => InputValidator.ValidateCode(code.Code, _security),

            WriteFileCommand write => InputValidator.ValidateFilePath(write.Path, _workspaceDirectory, _security),

            ReadFileCommand read => InputValidator.ValidateFilePath(read.Path, _workspaceDirectory, _security),

            CopyFileCommand copy =>
                InputValidator.ValidateFilePath(copy.Source, _workspaceDirectory, _security) is { IsValid: false } srcResult ? srcResult :
                InputValidator.ValidateFilePath(copy.Destination, _workspaceDirectory, _security),

            CreateDirectoryCommand createDir => InputValidator.ValidateFilePath(createDir.Path, _workspaceDirectory, _security),

            ListFilesCommand list => InputValidator.ValidateFilePath(list.Path, _workspaceDirectory, _security),

            DiffCommand diff => ValidateOptionalPaths(diff.OriginalPath, diff.ModifiedPath),

            // The patch itself can name the file it changes.
            ApplyPatchCommand patch => ValidateOptionalPaths(TextEdits.PatchTarget(patch)),

            ExecuteShellCommand shell => InputValidator.ValidateShellCommand(
                $"{shell.CommandName} {string.Join(" ", shell.Args)}", _security),

            InstallPackagesCommand install =>
                ValidateOptionalPaths(install.RequirementsFile) is { IsValid: false } refused ? refused :
                InputValidator.ValidatePackageNames(install.Packages),

            _ => ValidationResult.Success()
        };
    }

    private ValidationResult ValidateOptionalPaths(params string?[] paths) =>
        paths
            .Where(path => !string.IsNullOrEmpty(path))
            .Select(path => InputValidator.ValidateFilePath(path!, _workspaceDirectory, _security))
            .FirstOrDefault(result => !result.IsValid) ?? ValidationResult.Success();

    private void LogCommandExecution(string sessionId, Command command, CommandResult result)
    {
        switch (command)
        {
            case ExecuteCodeCommand:
                _auditLogger.LogCodeExecution(sessionId, _userId, result.Success,
                    result.DurationMs, result.Error);
                break;

            case WriteFileCommand write:
                _auditLogger.LogFileOperation(sessionId, _userId, AuditEventType.FileWrite,
                    write.Path, result.Success, result.Error);
                break;

            case ReadFileCommand read:
                _auditLogger.LogFileOperation(sessionId, _userId, AuditEventType.FileRead,
                    read.Path, result.Success, result.Error);
                break;

            case ApplyPatchCommand { DryRun: false } patch:
                _auditLogger.LogFileOperation(sessionId, _userId, AuditEventType.FileWrite,
                    TextEdits.PatchTarget(patch) ?? string.Empty, result.Success, result.Error);
                break;

            case CopyFileCommand copy:
                _auditLogger.LogFileOperation(sessionId, _userId, AuditEventType.FileWrite,
                    copy.Destination, result.Success, result.Error);
                break;

            case CreateDirectoryCommand createDir:
                _auditLogger.LogFileOperation(sessionId, _userId, AuditEventType.DirectoryCreate,
                    createDir.Path, result.Success, result.Error);
                break;

            case ExecuteShellCommand shell:
                _auditLogger.LogEvent(new AuditLog
                {
                    SessionId = sessionId,
                    UserId = _userId,
                    EventType = AuditEventType.ShellCommand,
                    Severity = result.Success ? AuditSeverity.Info : AuditSeverity.Warning,
                    CommandType = "shell",
                    Description = $"Shell command: {shell.CommandName} {string.Join(" ", shell.Args)}",
                    Success = result.Success,
                    Error = result.Error,
                    DurationMs = result.DurationMs
                });
                break;

            case InstallPackagesCommand install:
                _auditLogger.LogPackageInstall(sessionId, _userId, install.Packages,
                    result.Success, result.DurationMs, result.Error);
                break;
        }
    }

    public Task<EnvironmentState> GetStateAsync(CancellationToken cancellationToken = default)
    {
        return _inner.GetStateAsync(cancellationToken);
    }

    public Task<ResourceUsage?> GetResourceUsageAsync(CancellationToken cancellationToken = default)
    {
        return _inner.GetResourceUsageAsync(cancellationToken);
    }

    public Task CleanupAsync(CancellationToken cancellationToken = default)
    {
        return _inner.CleanupAsync(cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        return _inner.DisposeAsync();
    }

    public Task<ResourceUsage> GetCurrentUsageAsync(CancellationToken cancellationToken = default) =>
        _inner is IResourceMonitor monitor ? monitor.GetCurrentUsageAsync(cancellationToken) : Task.FromResult(new ResourceUsage());

    public Task<ResourceViolation?> CheckViolationsAsync(ResourceLimits limits, CancellationToken cancellationToken = default) =>
        _inner is IResourceMonitor monitor ? monitor.CheckViolationsAsync(limits, cancellationToken) : Task.FromResult<ResourceViolation?>(null);

    public Task<List<ResourceUsage>> GetUsageHistoryAsync(int count = 10, CancellationToken cancellationToken = default) =>
        _inner is IResourceMonitor monitor ? monitor.GetUsageHistoryAsync(count, cancellationToken) : Task.FromResult(new List<ResourceUsage>());
}
