using CodeBeaker.Commands.Models;

namespace CodeBeaker.Runtimes;

/// <summary>
/// How a language's source file is run and how its packages are installed. The one table behind
/// <c>execute</c> and <c>install_packages</c>, for a container and for the host alike.
/// </summary>
/// <param name="Extension">The extension the interpreter or compiler expects.</param>
/// <param name="Command">What runs the file; the file's path follows.</param>
internal sealed record CodeLaunch(string Extension, IReadOnlyList<string> Command)
{
    private static readonly CodeLaunch _python = new(".py", ["python3", "-u"]);
    private static readonly CodeLaunch _javaScript = new(".js", ["node"]);
    private static readonly CodeLaunch _typeScript = new(".ts", ["node"]);
    private static readonly CodeLaunch _go = new(".go", ["go", "run"]);

    // A single file is published ahead-of-time compiled unless told otherwise, and even running it
    // then wants the native compiler's package — which a session without a network cannot get.
    private static readonly CodeLaunch _cSharp = new(".cs", ["dotnet", "run", "-p:PublishAot=false", "--file"]);
    private static readonly CodeLaunch _java = new(".java", ["java"]);

    /// <summary><see langword="null"/> when nothing here knows how to run the language.</summary>
    public static CodeLaunch? For(string language) => language.ToLowerInvariant() switch
    {
        "python" or "python3" or "py" => _python,
        "javascript" or "js" or "node" or "nodejs" => _javaScript,
        "typescript" or "ts" => _typeScript,
        "go" or "golang" => _go,
        "csharp" or "cs" or "dotnet" => _cSharp,
        "java" => _java,
        _ => null
    };

    /// <summary>
    /// A name for the file the code is written to. Not hidden and not starting with an underscore:
    /// the Go tool ignores such files.
    /// </summary>
    public string NewFileName() => $"code_{Guid.NewGuid():N}{Extension}";

    /// <summary>
    /// The arguments <c>pip</c> takes. A requirements file that does not exist is left for pip to
    /// report; dropping it would report an installation that did not happen.
    /// </summary>
    public static List<string> PipArguments(InstallPackagesCommand command)
    {
        List<string> arguments = ["install", .. command.Packages, .. command.Flags];
        if (!string.IsNullOrEmpty(command.RequirementsFile))
        {
            arguments.AddRange(["-r", command.RequirementsFile]);
        }

        return arguments;
    }

    /// <summary>The arguments <c>npm</c> takes. Without packages it installs what package.json lists.</summary>
    public static List<string> NpmArguments(InstallPackagesCommand command)
    {
        List<string> arguments = ["install"];
        if (command.Global)
        {
            arguments.Add("--global");
        }

        return [.. arguments, .. command.Packages, .. command.Flags];
    }
}
