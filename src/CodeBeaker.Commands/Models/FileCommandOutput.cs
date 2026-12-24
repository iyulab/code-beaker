using System.Text.Json.Serialization;

namespace CodeBeaker.Commands.Models;

/// <summary>
/// <see cref="CommandResult.Result"/> of a <see cref="WriteFileCommand"/> — on every runtime.
/// </summary>
/// <param name="Path">The path as the command gave it.</param>
/// <param name="Bytes">How many bytes the command wrote.</param>
public sealed record WriteFileOutput(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("bytes")] int Bytes);

/// <summary>
/// <see cref="CommandResult.Result"/> of a <see cref="ReadFileCommand"/> — on every runtime.
/// </summary>
/// <param name="Path">The path as the command gave it.</param>
/// <param name="Content">The file's text.</param>
public sealed record ReadFileOutput(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("content")] string Content);

/// <summary>
/// <see cref="CommandResult.Result"/> of a <see cref="ListFilesCommand"/> — on every runtime.
/// </summary>
/// <param name="Tree">The listed directory, with what is in it as children.</param>
public sealed record ListFilesOutput(
    [property: JsonPropertyName("tree")] FileTreeNode Tree);
