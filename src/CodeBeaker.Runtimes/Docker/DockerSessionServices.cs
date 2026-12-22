using System.Diagnostics;
using CodeBeaker.Commands;
using CodeBeaker.Commands.Models;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace CodeBeaker.Runtimes.Docker;

/// <summary>
/// The services one sandbox started. They share a network with it that leads nowhere else, so a service reaches
/// neither the internet nor the host nor another session, and a sandbox without network access still has none.
/// Containers and network carry the sandbox's id as a label: whoever closes the sandbox finds them, also after
/// the process that started them is gone.
/// </summary>
internal sealed class DockerSessionServices(IDockerClient docker, CommandExecutor commands, DockerRuntimeOptions options)
{
    private const string SandboxLabel = "codebeaker.sandbox";
    private const string LogTail = "20";

    private static readonly TimeSpan ReadyInterval = TimeSpan.FromSeconds(1);

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<CommandResult> StartAsync(StartServiceCommand command, string sandboxId, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();

        // Looked up by hand: configuration binding may have replaced the dictionary, and its comparer with it.
        var offered = options.Services.FirstOrDefault(s => string.Equals(s.Key, command.Service?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (offered.Value is not { } service)
        {
            var names = options.Services.Count == 0 ? "none" : string.Join(", ", options.Services.Keys.Order(StringComparer.Ordinal));
            return Done(CommandResult.Fail($"This host offers no service '{command.Service}'. Offered: {names}."));
        }

        var host = offered.Key.ToLowerInvariant();
        var name = $"{NetworkName(sandboxId)}-{host}";
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!await IsRunningAsync(name, cancellationToken))
            {
                await RunAsync(service, host, name, sandboxId, cancellationToken);
            }

            return Done(CommandResult.Ok(new StartedService(host, service.Connection)));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return Done(CommandResult.Fail($"The service '{host}' could not be started: {ex.Message}"));
        }
        finally
        {
            _gate.Release();
        }

        CommandResult Done(CommandResult result)
        {
            result.Id = command.Id;
            result.DurationMs = (int)watch.ElapsedMilliseconds;
            return result;
        }
    }

    /// <summary>
    /// Removes what the sandbox started, with its data. Best effort, like the removal of the sandbox itself:
    /// what stays behind is collected by <see cref="DockerCleanupService"/>.
    /// </summary>
    public static async Task RemoveAllAsync(IDockerClient docker, string sandboxId, CancellationToken cancellationToken)
    {
        try
        {
            var ofSandbox = new Dictionary<string, IDictionary<string, bool>>
            {
                ["label"] = new Dictionary<string, bool> { [$"{SandboxLabel}={sandboxId}"] = true },
            };
            foreach (var container in await docker.Containers.ListContainersAsync(new() { All = true, Filters = ofSandbox }, cancellationToken))
            {
                await RemoveAsync(docker, container.ID, cancellationToken);
            }

            foreach (var network in await docker.Networks.ListNetworksAsync(new() { Filters = ofSandbox }, cancellationToken))
            {
                await docker.Networks.DeleteNetworkAsync(network.ID, cancellationToken);
            }
        }
        catch
        {
            // Left to the sweep.
        }
    }

    private async Task RunAsync(DockerServiceOptions service, string host, string name, string sandboxId, CancellationToken cancellationToken)
    {
        await DockerImages.EnsureAsync(
            docker, service.Image, $"It is set in {nameof(DockerRuntimeOptions)}.{nameof(DockerRuntimeOptions.Services)}.", cancellationToken);
        var network = await JoinNetworkAsync(sandboxId, cancellationToken);

        // One that stopped, or that a caller gave up on before it was ready.
        await RemoveAsync(docker, name, cancellationToken);
        try
        {
            var container = await docker.Containers.CreateContainerAsync(
                new CreateContainerParameters
                {
                    Name = name,
                    Image = service.Image,
                    Env = [.. service.Environment.Select(e => $"{e.Key}={e.Value}")],
                    Labels = Labels(sandboxId),
                    HostConfig = new HostConfig
                    {
                        NetworkMode = network,
                        Memory = service.MemoryLimitMB * 1024 * 1024,
                        SecurityOpt = ["no-new-privileges"],
                    },
                    NetworkingConfig = new NetworkingConfig
                    {
                        EndpointsConfig = new Dictionary<string, EndpointSettings> { [network] = new() { Aliases = [host] } },
                    },
                },
                cancellationToken);
            await docker.Containers.StartContainerAsync(container.ID, new ContainerStartParameters(), cancellationToken);
            await WaitUntilReadyAsync(service, container.ID, cancellationToken);
        }
        catch
        {
            // Not left half-started: the next call would take it for a ready one.
            await RemoveAsync(docker, name, CancellationToken.None);
            throw;
        }
    }

    /// <summary>The network of the sandbox's services, with the sandbox on it.</summary>
    private async Task<string> JoinNetworkAsync(string sandboxId, CancellationToken cancellationToken)
    {
        var name = NetworkName(sandboxId);
        var sandbox = await docker.Containers.InspectContainerAsync(sandboxId, cancellationToken);
        var joined = sandbox.NetworkSettings?.Networks ?? new Dictionary<string, EndpointSettings>();
        if (joined.ContainsKey(name))
        {
            return name;
        }

        try
        {
            await docker.Networks.InspectNetworkAsync(name, cancellationToken);
        }
        catch (DockerApiException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            await docker.Networks.CreateNetworkAsync(
                new NetworksCreateParameters
                {
                    Name = name,
                    Driver = "bridge",
                    Internal = true,
                    Labels = Labels(sandboxId),
                    // "Internal" alone still gives the host an address on the network, and with it every
                    // port the host listens on.
                    Options = new Dictionary<string, string> { ["com.docker.network.bridge.inhibit_ipv4"] = "true" },
                },
                cancellationToken);
        }

        // Docker joins no second network to a container on "none", which is what a sandbox without access is on.
        if (joined.ContainsKey("none"))
        {
            await docker.Networks.DisconnectNetworkAsync("none", new NetworkDisconnectParameters { Container = sandboxId }, cancellationToken);
        }

        await docker.Networks.ConnectNetworkAsync(name, new NetworkConnectParameters { Container = sandboxId }, cancellationToken);
        return name;
    }

    private async Task WaitUntilReadyAsync(DockerServiceOptions service, string containerId, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(service.StartTimeout);
        try
        {
            while (true)
            {
                if (!await IsRunningAsync(containerId, limit.Token))
                {
                    throw new InvalidOperationException($"it stopped by itself. Its last output:\n{await LastOutputAsync(containerId, cancellationToken)}");
                }

                if (service.ReadyCommand is not [var command, .. var args])
                {
                    return;
                }

                var probe = new ExecuteShellCommand { CommandName = command, Args = [.. args], WorkingDirectory = "/" };
                if ((await commands.ExecuteAsync(probe, containerId, limit.Token)).Success)
                {
                    return;
                }

                await Task.Delay(ReadyInterval, limit.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"it was not ready within {service.StartTimeout.TotalSeconds:0} seconds. Its last output:\n{await LastOutputAsync(containerId, cancellationToken)}");
        }
    }

    private async Task<string> LastOutputAsync(string containerId, CancellationToken cancellationToken)
    {
        using var stream = await docker.Containers.GetContainerLogsAsync(
            containerId, new ContainerLogsParameters { ShowStdout = true, ShowStderr = true, Tail = LogTail }, cancellationToken);
        var (stdout, stderr) = await stream.ReadOutputToEndAsync(cancellationToken);
        return (stdout + stderr).Trim();
    }

    private async Task<bool> IsRunningAsync(string container, CancellationToken cancellationToken)
    {
        try
        {
            return (await docker.Containers.InspectContainerAsync(container, cancellationToken)).State?.Running == true;
        }
        catch (DockerContainerNotFoundException)
        {
            return false;
        }
    }

    private static async Task RemoveAsync(IDockerClient docker, string container, CancellationToken cancellationToken)
    {
        try
        {
            await docker.Containers.RemoveContainerAsync(
                container, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, cancellationToken);
        }
        catch (DockerContainerNotFoundException)
        {
            // Nothing to remove.
        }
    }

    private static string NetworkName(string sandboxId) => $"codebeaker-{sandboxId[..12]}";

    private static Dictionary<string, string> Labels(string sandboxId) => new()
    {
        ["codebeaker.runtime"] = "docker",
        ["codebeaker.created"] = DateTime.UtcNow.ToString("o"),
        [SandboxLabel] = sandboxId,
    };
}
