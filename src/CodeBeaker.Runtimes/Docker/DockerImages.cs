using Docker.DotNet;
using Docker.DotNet.Models;

namespace CodeBeaker.Runtimes.Docker;

internal static class DockerImages
{
    /// <summary>
    /// 데몬에 <paramref name="image"/>가 없으면 pull한다 — <c>docker run</c>이 하는 것과
    /// 같은 온디맨드 fetch이지만 Docker.DotNet의 <c>CreateContainerAsync</c>는 이걸 직접
    /// 해주지 않는다.
    /// </summary>
    /// <param name="advice">What the reader of the error can set, as a sentence.</param>
    public static async Task EnsureAsync(IDockerClient docker, string image, string advice, CancellationToken cancellationToken)
    {
        if (await ExistsAsync(docker, image, cancellationToken))
        {
            return;
        }

        // 태그는 마지막 '/' 뒤의 ':' 이다 — 그 앞의 ':' 는 레지스트리 포트다. digest 로 지정한
        // 이미지는 이름에 그대로 두어야 데몬이 digest 로 받는다.
        var separator = image.Contains('@') ? -1 : image.IndexOf(':', image.LastIndexOf('/') + 1);
        var parameters = separator < 0
            ? new ImagesCreateParameters { FromImage = image, Tag = image.Contains('@') ? null : "latest" }
            : new ImagesCreateParameters { FromImage = image[..separator], Tag = image[(separator + 1)..] };

        string? reason = null;
        try
        {
            await docker.Images.CreateImageAsync(
                parameters,
                authConfig: null,
                progress: new PullErrors(message => reason = message),
                cancellationToken);
        }
        catch (DockerApiException e)
        {
            reason = e.Message;
        }

        // 데몬은 200 으로 응답을 시작한 뒤 본문으로 실패를 알리기도 한다. 그래서 예외가 없었다는
        // 것이 아니라 이미지가 실제로 있는지를 본다.
        if (!await ExistsAsync(docker, image, cancellationToken))
        {
            throw new InvalidOperationException(
                $"The image '{image}' is not on the Docker host and could not be pulled"
                + $"{(string.IsNullOrWhiteSpace(reason) ? "" : $": {reason.Trim().TrimEnd('.')}")}. {advice}");
        }
    }

    private static async Task<bool> ExistsAsync(IDockerClient docker, string image, CancellationToken cancellationToken)
    {
        try
        {
            await docker.Images.InspectImageAsync(image, cancellationToken);
            return true;
        }
        catch (DockerImageNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Synchronous on purpose: <see cref="Progress{T}"/> posts its callbacks, so an error could arrive after the pull returned.</summary>
    private sealed class PullErrors(Action<string> report) : IProgress<JSONMessage>
    {
        public void Report(JSONMessage value)
        {
            if (value.Error?.Message is { Length: > 0 } message)
            {
                report(message);
            }
        }
    }
}
