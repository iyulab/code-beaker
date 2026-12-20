using CodeBeaker.Runtimes.Docker;

namespace CodeBeaker.Benchmarks;

internal static class BenchmarkImages
{
    /// <summary>The images scripts/build-runtime-images builds from this working tree.</summary>
    public static DockerRuntimeOptions Local => new() { ImageRegistry = "", ImageTag = "latest" };
}
