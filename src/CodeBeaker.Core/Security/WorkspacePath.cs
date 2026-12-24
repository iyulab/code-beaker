namespace CodeBeaker.Core.Security;

/// <summary>
/// Where a path given in a command is on a host that keeps the session's workspace in a directory
/// of its own. Validation and execution both ask here: a path checked as one file and then opened
/// as another would make the check worthless.
/// </summary>
public static class WorkspacePath
{
    /// <summary>The workspace's path inside a container, accepted by every runtime as the workspace.</summary>
    public const string Virtual = "/workspace";

    /// <summary>
    /// The full path <paramref name="path"/> means. A relative path starts at the workspace, and so
    /// does one under <see cref="Virtual"/>; any other absolute path is itself.
    /// </summary>
    public static string Resolve(string path, string workspaceDirectory)
    {
        var workspace = Path.GetFullPath(workspaceDirectory);

        if (path == Virtual)
        {
            return workspace;
        }

        if (path.StartsWith(Virtual + "/", StringComparison.Ordinal))
        {
            path = path[(Virtual.Length + 1)..].TrimStart('/');
        }

        return Path.GetFullPath(path, workspace);
    }

    /// <summary>Whether a full path is the workspace or something in it.</summary>
    public static bool IsInside(string fullPath, string workspaceDirectory)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(workspaceDirectory), fullPath);
        return relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }
}
