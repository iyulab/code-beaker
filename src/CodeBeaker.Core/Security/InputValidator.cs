using System.Text.RegularExpressions;
using CodeBeaker.Core.Models;

namespace CodeBeaker.Core.Security;

/// <summary>
/// Input validation and sanitization utility
/// </summary>
public static class InputValidator
{
    /// <summary>
    /// Validate code input
    /// </summary>
    public static ValidationResult ValidateCode(string code, SecurityConfig config)
    {
        if (string.IsNullOrEmpty(code))
        {
            return ValidationResult.Fail("Code cannot be empty");
        }

        if (code.Length > config.MaxCodeLength)
        {
            return ValidationResult.Fail($"Code exceeds maximum length of {config.MaxCodeLength} characters");
        }

        // Check for dangerous patterns in code
        foreach (var pattern in config.BlockedCommandPatterns)
        {
            if (Matches(code, pattern))
            {
                return ValidationResult.Fail($"Code contains blocked pattern: {pattern}");
            }
        }

        return ValidationResult.Success();
    }

    /// <summary>
    /// Validate file path
    /// </summary>
    public static ValidationResult ValidateFilePath(string path, string workspaceDirectory, SecurityConfig config)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return ValidationResult.Fail("File path cannot be empty");
        }

        // The same text names different files on different systems: '\\' and a drive letter mean
        // something to Windows and are parts of a name elsewhere. Outside on either reading is outside.
        var windowsReading = path.Replace('\\', '/');
        var hasDrive = path is [_, ':', ..];

        // Normalize path
        try
        {
            path = WorkspacePath.Resolve(path, workspaceDirectory);
        }
        catch (Exception ex)
        {
            return ValidationResult.Fail($"Invalid file path: {ex.Message}");
        }

        // Check if path is within workspace (sandbox)
        if (config.SandboxRestrictFilesystem)
        {
            if (!WorkspacePath.IsInside(path, workspaceDirectory)
                || !WorkspacePath.IsInside(WorkspacePath.Resolve(windowsReading, workspaceDirectory), workspaceDirectory)
                || (hasDrive && !OperatingSystem.IsWindows()))
            {
                return ValidationResult.Fail("File path must be within workspace directory");
            }
        }

        // Check blocked path patterns
        foreach (var pattern in config.BlockedPathPatterns)
        {
            if (Matches(path, pattern))
            {
                return ValidationResult.Fail($"File path matches blocked pattern: {pattern}");
            }
        }

        // Check file extension
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (!string.IsNullOrEmpty(extension) &&
            config.AllowedFileExtensions.Count > 0 &&
            !config.AllowedFileExtensions.Contains(extension))
        {
            return ValidationResult.Fail($"File extension '{extension}' is not allowed");
        }

        return ValidationResult.Success();
    }

    /// <summary>
    /// Validate shell command
    /// </summary>
    public static ValidationResult ValidateShellCommand(string command, SecurityConfig config)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return ValidationResult.Fail("Shell command cannot be empty");
        }

        if (config.SandboxDisableShellCommands)
        {
            return ValidationResult.Fail("Shell commands are disabled in sandbox mode");
        }

        // Check for dangerous command patterns
        foreach (var pattern in config.BlockedCommandPatterns)
        {
            if (Matches(command, pattern))
            {
                return ValidationResult.Fail($"Shell command contains blocked pattern: {pattern}");
            }
        }

        return ValidationResult.Success();
    }

    /// <summary>
    /// Validate package names
    /// </summary>
    public static ValidationResult ValidatePackageNames(List<string> packages)
    {
        if (packages == null || packages.Count == 0)
        {
            return ValidationResult.Success();
        }

        foreach (var package in packages)
        {
            if (string.IsNullOrWhiteSpace(package))
            {
                return ValidationResult.Fail("Package name cannot be empty");
            }

            // Check for command injection attempts
            if (package.Contains(';') || package.Contains('&') || package.Contains('|') ||
                package.Contains('`') || package.Contains('$') || package.Contains('\n'))
            {
                return ValidationResult.Fail($"Package name contains invalid characters: {package}");
            }

            // Basic length check
            if (package.Length > 200)
            {
                return ValidationResult.Fail($"Package name too long: {package}");
            }
        }

        return ValidationResult.Success();
    }

    /// <summary>
    /// Sanitize output (truncate if too long)
    /// </summary>
    public static string SanitizeOutput(string output, SecurityConfig config)
    {
        if (string.IsNullOrEmpty(output))
        {
            return output;
        }

        if (config.MaxOutputLength is { } limit && output.Length > limit)
        {
            return output[..limit] +
                   $"\n\n[Output truncated: {output.Length} chars total, showing first {limit}]";
        }

        return output;
    }

    /// <summary>
    /// A pattern that takes too long to decide counts as matched: the settings are there to refuse,
    /// and letting the command through would leave the caller believing they did.
    /// </summary>
    private static bool Matches(string text, string pattern)
    {
        try
        {
            return Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    /// <summary>
    /// Refuses settings that cannot be applied, before a session is opened with them.
    /// </summary>
    /// <exception cref="ArgumentException">A pattern is not a regular expression, or a limit is negative.</exception>
    public static void ValidateConfig(SecurityConfig config)
    {
        foreach (var pattern in config.BlockedPathPatterns.Concat(config.BlockedCommandPatterns))
        {
            _ = new Regex(pattern);
        }

        foreach (var (name, limit) in new[]
        {
            (nameof(config.MaxCodeLength), config.MaxCodeLength),
            (nameof(config.MaxOutputLength), config.MaxOutputLength),
            (nameof(config.ExecutionsPerMinute), config.ExecutionsPerMinute),
            (nameof(config.MaxExecutionsPerSession), config.MaxExecutionsPerSession),
        })
        {
            if (limit < 0)
            {
                throw new ArgumentException($"{name} cannot be negative; leave it out for no limit.");
            }
        }
    }

    /// <summary>
    /// Validate session limits
    /// </summary>
    public static ValidationResult ValidateSessionLimits(Session session, SecurityConfig config)
    {
        if (session.ExecutionCount >= config.MaxExecutionsPerSession)
        {
            return ValidationResult.Fail($"Session execution limit reached ({config.MaxExecutionsPerSession})");
        }

        return ValidationResult.Success();
    }
}

/// <summary>
/// Validation result
/// </summary>
public sealed class ValidationResult
{
    public bool IsValid { get; set; }
    public string? ErrorMessage { get; set; }

    public static ValidationResult Success() => new() { IsValid = true };
    public static ValidationResult Fail(string message) => new() { IsValid = false, ErrorMessage = message };
}
