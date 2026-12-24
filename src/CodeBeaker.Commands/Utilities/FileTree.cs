using CodeBeaker.Commands.Models;

namespace CodeBeaker.Commands.Utilities;

/// <summary>
/// Builds the tree a <see cref="ListFilesCommand"/> returns from a flat list of entries, so that
/// every runtime names and nests them the same way. Paths are separated by '/', whatever the host.
/// </summary>
public static class FileTree
{
    /// <summary>One listed entry. <paramref name="Path"/> starts with the listed directory's path.</summary>
    public readonly record struct Entry(string Path, bool IsDirectory, long Size, DateTime Modified);

    /// <param name="rootPath">The listed directory, as the command gave it.</param>
    /// <param name="entries">What was found, the directory itself included or not.</param>
    public static FileTreeNode Build(string rootPath, IEnumerable<Entry> entries)
    {
        var rootKey = TrimTrailingSlash(rootPath);
        var root = new FileTreeNode
        {
            Name = rootKey == "." ? "." : FileName(rootKey),
            Path = rootPath,
            Type = FileEntryType.Directory,
            Children = []
        };
        var nodes = new Dictionary<string, FileTreeNode>(StringComparer.Ordinal) { [rootKey] = root };

        foreach (var entry in entries)
        {
            var path = TrimTrailingSlash(entry.Path);
            if (!nodes.TryGetValue(path, out var node))
            {
                node = Add(path, entry.IsDirectory);
            }

            node.Size = entry.Size;
            node.Modified = entry.Modified;
        }

        return root;

        FileTreeNode Add(string path, bool isDirectory)
        {
            var node = new FileTreeNode
            {
                Name = FileName(path),
                Path = path,
                Type = isDirectory ? FileEntryType.Directory : FileEntryType.File,
                Children = isDirectory ? [] : null
            };
            nodes[path] = node;

            // A name filter lists a file without the directories it is in; those are added here,
            // or the file would have no place in the tree.
            var slash = path.LastIndexOf('/');
            var parentPath = slash > 0 ? path[..slash] : rootKey;
            if (!nodes.TryGetValue(parentPath, out var parent))
            {
                parent = Add(parentPath, isDirectory: true);
            }

            parent.Children?.Add(node);
            return node;
        }
    }

    private static string TrimTrailingSlash(string path) => path.Length > 1 ? path.TrimEnd('/') : path;

    private static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];
}
