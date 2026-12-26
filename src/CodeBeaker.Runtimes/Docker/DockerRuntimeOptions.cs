using System.Reflection;
using CodeBeaker.Core.Models;

namespace CodeBeaker.Runtimes.Docker;

/// <summary>
/// Which images the Docker runtime opens sessions on. The defaults name the images published with
/// this version of the package, so a machine that has only Docker pulls what it needs on first use.
/// </summary>
public sealed class DockerRuntimeOptions
{
    /// <summary>The registry the images are published to.</summary>
    public const string PublishedRegistry = "ghcr.io/iyulab";

    /// <summary>The tag of the images published with this version of the package.</summary>
    public static string PublishedTag { get; } = "v" + PackageVersion();

    /// <summary>
    /// Registry host with an optional path, without a trailing slash — a mirror, for example. Empty
    /// names images that exist only on the Docker host, such as the ones
    /// <c>scripts/build-runtime-images</c> builds (with <see cref="ImageTag"/> set to <c>latest</c>).
    /// </summary>
    public string? ImageRegistry { get; set; } = PublishedRegistry;

    /// <summary>The tag of every runtime image.</summary>
    public string ImageTag { get; set; } = PublishedTag;

    /// <summary>
    /// Whether a session may name its own image (<see cref="SessionConfig.DockerImage"/>). Off by default:
    /// the host then pulls and runs whatever the caller names, including images that run as root. A
    /// session that names one while this is off is refused, not opened on the default image.
    /// </summary>
    public bool AllowSessionImage { get; set; }

    /// <summary>
    /// Linux capabilities a session's container keeps, such as <c>CHOWN</c> or <c>DAC_OVERRIDE</c>. Empty by
    /// default: every capability is dropped. The published images run as an ordinary user and have none
    /// to lose; an image that runs as root needs some for a package manager or to write files another user owns.
    /// </summary>
    public IList<string> KeepCapabilities { get; set; } = [];

    /// <summary>
    /// Whether a process may gain privileges its parent does not have, as <c>sudo</c> and other set-user-ID
    /// programs do. Off by default.
    /// </summary>
    public bool AllowPrivilegeEscalation { get; set; }

    /// <summary>
    /// The most processes and threads a session may have at once unless it sets
    /// <see cref="Core.Interfaces.ResourceLimits.MaxProcesses"/>. Without a limit a session that keeps forking takes the
    /// Docker host down with it. Null removes the limit.
    /// </summary>
    public int? DefaultMaxProcesses { get; set; } = 4096;

    /// <summary>
    /// The memory in MB a session may use unless it sets <see cref="SessionConfig.MemoryLimitMB"/>. Without a limit one
    /// session can take all the memory of the Docker host. Null removes the limit.
    /// </summary>
    public long? DefaultMemoryLimitMB { get; set; } = 2048;

    /// <summary>
    /// The services a session may start next to it, by the name it asks for — also their host name in the
    /// session, so letters, digits and hyphens only. Empty by default. A service has no way out of the session's own network.
    /// </summary>
    public Dictionary<string, DockerServiceOptions> Services { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The image a session in <paramref name="language"/> runs on unless it names its own.</summary>
    public string ImageFor(LanguageDescriptor language)
    {
        ArgumentNullException.ThrowIfNull(language);
        ArgumentException.ThrowIfNullOrWhiteSpace(ImageTag);

        var image = $"{language.ImageName}:{ImageTag}";
        return string.IsNullOrWhiteSpace(ImageRegistry) ? image : $"{ImageRegistry.TrimEnd('/')}/{image}";
    }

    // The informational version carries the pre-release label, which the assembly version drops; the
    // commit after '+' is no part of the published tag.
    private static string PackageVersion() =>
        typeof(DockerRuntimeOptions).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
}
