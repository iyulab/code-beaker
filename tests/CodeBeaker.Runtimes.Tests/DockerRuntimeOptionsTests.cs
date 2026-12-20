using System.Text.RegularExpressions;
using System.Xml.Linq;
using CodeBeaker.Runtimes.Docker;
using FluentAssertions;
using Xunit;

namespace CodeBeaker.Runtimes.Tests;

public sealed class DockerRuntimeOptionsTests
{
    /// <summary>
    /// The default has to name an image the release of this very version publishes, or a machine
    /// that only installed the package cannot open a session.
    /// </summary>
    [Fact]
    public void Default_NamesTheImagePublishedWithThisVersion()
    {
        var version = XDocument
            .Load(Path.Combine(RuntimeImageFiles.RepositoryRoot().FullName, "Directory.Build.props"))
            .Descendants("Version").Single().Value;

        new DockerRuntimeOptions().ImageFor(LanguageCatalog.Resolve("python"))
            .Should().Be($"ghcr.io/iyulab/codebeaker-python:v{version}");
    }

    /// <summary>The release tag is `vX.Y.Z`, and the publish job has to push the images under exactly that.</summary>
    [Fact]
    public void PublishJob_TagsTheImagesWithTheReleaseTag()
    {
        var workflow = RuntimeImageFiles.ReadWorkflow("ci.yml");

        workflow.Should().Contain("TAG: ${{ github.ref_name }}").And.Contain("--tag \"$image:$TAG\"");

        var combined = Regex.Match(workflow, @"for name in (?<names>[a-z ]+); do\s+image=").Groups["names"].Value.Split(' ');
        combined.Should().BeEquivalentTo(
            LanguageCatalog.All.Select(language => language.ImageName["codebeaker-".Length..]),
            "an image left out of the last step has no tag anyone can pull");
    }

    [Theory]
    [InlineData(null, "latest", "codebeaker-python:latest")]
    [InlineData("", "dev", "codebeaker-python:dev")]
    [InlineData("localhost:5000/mirror/", "v1", "localhost:5000/mirror/codebeaker-python:v1")]
    public void ImageFor_CombinesRegistryNameAndTag(string? registry, string tag, string expected)
    {
        var options = new DockerRuntimeOptions { ImageRegistry = registry, ImageTag = tag };

        options.ImageFor(LanguageCatalog.Resolve("py")).Should().Be(expected);
    }
}
