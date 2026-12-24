using System.Text;
using CodeBeaker.Commands.Interfaces;
using Docker.DotNet;

namespace CodeBeaker.Commands;

/// <summary>
/// Default <see cref="IContainerExecStreamIO"/> that reads and writes a real Docker
/// multiplexed exec stream.
/// </summary>
public sealed class DockerContainerExecStreamIO : IContainerExecStreamIO
{
    public async Task WriteInputAsync(MultiplexedStream stream, Stream content, CancellationToken cancellationToken)
    {
        var buffer = new byte[80 * 1024];
        int read;
        while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await stream.WriteAsync(buffer, 0, read, cancellationToken);
        }

        stream.CloseWrite();
    }

    public async Task<(string Stdout, string Stderr)> ReadOutputAsync(MultiplexedStream stream, CancellationToken cancellationToken)
    {
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        var buffer = new byte[16 * 1024];

        while (true)
        {
            var result = await stream.ReadOutputAsync(buffer, 0, buffer.Length, cancellationToken);
            if (result.EOF)
            {
                break;
            }

            var target = result.Target == MultiplexedStream.TargetStream.StandardError ? stderr : stdout;
            target.Write(buffer, 0, result.Count);
        }

        // Decoded only now: a piece can end in the middle of a character.
        return (Text(stdout), Text(stderr));
    }

    private static string Text(MemoryStream bytes) => Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
}
