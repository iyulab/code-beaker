using System.Globalization;
using System.Net;
using CodeBeaker.Commands;
using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Monitoring;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace CodeBeaker.Runtimes.Docker;

/// <summary>
/// Docker 컨테이너 기반 런타임
/// </summary>
public sealed class DockerRuntime : IExecutionRuntime, IReconnectableRuntime
{
    private readonly DockerClient _docker;
    private readonly CommandExecutor _commandExecutor;
    private readonly DockerRuntimeOptions _options;

    /// <param name="options">어떤 이미지로 세션을 여는지. 없으면 이 패키지 판과 함께 발행된 이미지.</param>
    public DockerRuntime(DockerRuntimeOptions? options = null)
    {
        _options = options ?? new DockerRuntimeOptions();

        // No endpoint is set on purpose: the builder then resolves one the way the docker CLI does
        // (DOCKER_HOST, the active context, the platform default).
        _docker = new DockerClientBuilder().Build();
        _commandExecutor = new CommandExecutor(_docker);
    }

    public string Name => "docker";

    public RuntimeType Type => RuntimeType.Docker;

    /// <summary>
    /// Docker 런타임은 <see cref="LanguageCatalog"/>에 이미지가 등록된 언어를 전부 받는다 —
    /// 정규 이름과 별칭 모두.
    /// </summary>
    public string[] SupportedEnvironments => LanguageCatalog.AllNames.ToArray();

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _docker.System.PingAsync(cancellationToken);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<IExecutionEnvironment> CreateEnvironmentAsync(
        RuntimeConfig config,
        CancellationToken cancellationToken = default)
    {
        if (!await IsAvailableAsync(cancellationToken))
        {
            throw new InvalidOperationException("Docker is not available");
        }

        var environment = new DockerEnvironment(_docker, _commandExecutor, config, _options);
        await environment.InitializeAsync(cancellationToken);
        return environment;
    }

    public RuntimeCapabilities GetCapabilities()
    {
        return new RuntimeCapabilities
        {
            SupportedCommands = CommandTypes.All,
            StartupTimeMs = 2000,
            MemoryOverheadMB = 250,
            Isolation = RuntimeIsolation.Container,
            SupportsFilesystemPersistence = true,
            // 이 런타임이 네트워크 접근을 제공할 수 있다는 뜻이며, 실제 개방 여부는
            // RuntimeConfig.Permissions.AllowNet 이 결정한다(BuildHostConfig 참고).
            SupportsNetworkAccess = true,
            MaxConcurrentExecutions = 50
        };
    }

    /// <summary>
    /// 기존 Docker 컨테이너에 재연결 (Phase 6.3)
    /// </summary>
    public async Task<IExecutionEnvironment?> ReconnectEnvironmentAsync(
        string environmentId,
        RuntimeConfig config,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // 컨테이너 존재 여부 확인
            var container = await _docker.Containers.InspectContainerAsync(environmentId, cancellationToken);

            if (container == null)
            {
                return null;
            }

            if (container.State?.Running != true)
            {
                // 멈춘 컨테이너는 되살릴 대상이 아니다. 여기서 걷어내지 않으면 호출자가
                // 이 답을 받고 세션 기록을 지우는 순간(그것이 계약이다) 이 컨테이너를
                // 가리키는 것이 아무것도 남지 않는다 — 라벨 기반 청소가 24시간 뒤
                // 프로세스 재시작 때 훑어 줄 때까지 자리만 차지한다.
                await RemoveContainerQuietlyAsync(environmentId, cancellationToken);
                return null;
            }

            // 기존 컨테이너에 재연결
            var environment = new DockerEnvironment(_docker, _commandExecutor, config, _options, environmentId);

            return environment;
        }
        catch (DockerContainerNotFoundException)
        {
            // 컨테이너가 확실히 없다 — 이것이 계약상의 null 이다.
            return null;
        }
        catch (DockerApiException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        // 그 밖의 예외(데몬 미기동, 연결 끊김 등)는 삼키지 않는다. "지금 확인할 수 없다"를
        // "없다"로 보고하면 호출자가 멀쩡한 환경을 사라진 것으로 판정하게 된다 —
        // 일시적 오류를 영구 상태로 굳히는 종류의 결함이다.
    }

    /// <summary>
    /// 정리는 최선 노력이다 — 실패해도 재연결 결과(되살릴 수 없음)는 달라지지 않으므로
    /// 호출자에게 전가하지 않는다. 남는 경우는 라벨 기반 청소가 뒤에서 받아 준다.
    /// </summary>
    private async Task RemoveContainerQuietlyAsync(string containerId, CancellationToken cancellationToken)
    {
        try
        {
            await _docker.Containers.RemoveContainerAsync(
                containerId,
                new ContainerRemoveParameters { Force = true },
                cancellationToken);
        }
        catch
        {
            // 이미 사라졌거나 지금은 지울 수 없다. 어느 쪽이든 되살릴 수 없다는 답은 같다.
        }

        await DockerSessionServices.RemoveAllAsync(_docker, containerId, cancellationToken);
    }
}

/// <summary>
/// Docker 컨테이너 실행 환경 (Phase 8.1: IResourceMonitor 구현 추가)
/// </summary>
internal sealed class DockerEnvironment : IExecutionEnvironment, IResourceMonitor
{
    private readonly ResourceUsageHistory _usageHistory = new();

    private readonly DockerClient _docker;
    private readonly CommandExecutor _commandExecutor;
    private readonly RuntimeConfig _config;
    private readonly DockerRuntimeOptions _options;
    private readonly DockerSessionServices _services;
    private string _containerId = string.Empty;

    public DockerEnvironment(
        DockerClient docker,
        CommandExecutor commandExecutor,
        RuntimeConfig config,
        DockerRuntimeOptions options,
        string? existingContainerId = null)
    {
        _docker = docker;
        _commandExecutor = commandExecutor;
        _config = config;
        _options = options;
        _services = new DockerSessionServices(docker, commandExecutor, options);

        // Phase 6.3: 기존 컨테이너 ID가 제공되면 재연결 모드
        if (!string.IsNullOrEmpty(existingContainerId))
        {
            _containerId = existingContainerId;
            State = EnvironmentState.Ready; // 이미 실행 중인 컨테이너
        }
    }

    /// <summary>
    /// 이 환경의 식별자 — 컨테이너 자신의 id다.
    ///
    /// 별도로 생성한 합성 id를 쓰면 호출자가 받은 식별자로는 컨테이너를 조회할 수도,
    /// 다른 호스트 인스턴스에서 재연결할 수도 없다(<see cref="ReconnectEnvironmentAsync"/>가
    /// 이 값을 그대로 inspect 대상으로 쓴다). 컨테이너가 만들어지기 전에는 비어 있다.
    /// </summary>
    public string EnvironmentId => _containerId;

    public RuntimeType RuntimeType => RuntimeType.Docker;

    public EnvironmentState State { get; private set; } = EnvironmentState.Initializing;

    public IReadOnlyList<string> SupportedCommands => CommandTypes.All;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Docker 이미지 결정
            var dockerImage = SelectImage(_config, _options);
            await DockerImages.EnsureAsync(
                _docker,
                dockerImage,
                $"To use images built on this host, set {nameof(DockerRuntimeOptions)}.{nameof(DockerRuntimeOptions.ImageRegistry)} "
                + $"to an empty string and {nameof(DockerRuntimeOptions.ImageTag)} to their tag.",
                cancellationToken);

            // 컨테이너 생성 (장기 실행)
            var createParams = new CreateContainerParameters
            {
                Image = dockerImage,
                Cmd = new[] { "sleep", "infinity" }, // Keep alive
                AttachStdout = true,
                AttachStderr = true,
                Tty = false,
                WorkingDir = "/workspace",
                Labels = new Dictionary<string, string>
                {
                    // `codebeaker.environment` 라벨은 두지 않는다 — 그 자리에 넣을 수 있는
                    // 유일한 값이던 합성 id 가 사라졌고, 환경의 식별자는 이제 컨테이너
                    // 자신의 id 이므로 같은 값을 라벨로 중복해 실을 이유가 없다.
                    // 좀비 정리는 `codebeaker.runtime` + `codebeaker.created` 로 한다.
                    ["codebeaker.language"] = _config.Environment,
                    ["codebeaker.created"] = DateTime.UtcNow.ToString("o"),
                    ["codebeaker.runtime"] = "docker"
                },
                HostConfig = BuildHostConfig(_config.ResourceLimits, _config.Permissions, _options)
            };

            var container = await _docker.Containers.CreateContainerAsync(createParams, cancellationToken);
            _containerId = container.ID;

            await _docker.Containers.StartContainerAsync(_containerId, new ContainerStartParameters(), cancellationToken);

            State = EnvironmentState.Ready;
        }
        catch (Exception)
        {
            State = EnvironmentState.Error;
            throw;
        }
    }

    public async Task<CommandResult> ExecuteAsync(
        Command command,
        CancellationToken cancellationToken = default)
    {
        if (State != EnvironmentState.Ready && State != EnvironmentState.Idle)
        {
            throw new InvalidOperationException($"Environment is not ready: {State}");
        }

        State = EnvironmentState.Running;

        try
        {
            var result = command switch
            {
                StartServiceCommand start => await _services.StartAsync(start, _containerId, cancellationToken),
                ExecuteShellCommand shell => await ShellAsync(shell, null, cancellationToken),
                ExecuteCodeCommand code => await RunCodeAsync(code, cancellationToken),
                InstallPackagesCommand install => await InstallPackagesAsync(install, cancellationToken),
                _ => await _commandExecutor.ExecuteAsync(command, _containerId, cancellationToken)
            };
            result.Id = command.Id;
            State = EnvironmentState.Idle;
            return result;
        }
        catch (Exception ex)
        {
            State = EnvironmentState.Error;
            return new CommandResult
            {
                Success = false,
                Error = ex.Message,
                DurationMs = 0
            };
        }
    }

    public async Task<CommandResult> ImportArchiveAsync(Stream archive, string destination, CancellationToken cancellationToken = default)
    {
        if (State != EnvironmentState.Ready && State != EnvironmentState.Idle)
        {
            throw new InvalidOperationException($"Environment is not ready: {State}");
        }

        State = EnvironmentState.Running;
        try
        {
            return await _commandExecutor.ImportArchiveAsync(archive, destination, _containerId, cancellationToken);
        }
        finally
        {
            State = EnvironmentState.Idle;
        }
    }

    /// <summary>
    /// Writes the code to a file in the workspace, runs it and removes the file. Which interpreters
    /// there are depends on the session's image; a missing one is the container's own error.
    /// </summary>
    private async Task<CommandResult> RunCodeAsync(ExecuteCodeCommand command, CancellationToken cancellationToken)
    {
        var language = string.IsNullOrWhiteSpace(command.Language) ? _config.Environment : command.Language;
        if (CodeLaunch.For(language) is not { } launch)
        {
            return CommandResult.Fail($"The docker runtime does not run '{language}' code");
        }

        var file = launch.NewFileName();
        var written = await _commandExecutor.ExecuteAsync(
            new WriteFileCommand { Path = file, Content = command.Code }, _containerId, cancellationToken);
        if (!written.Success)
        {
            return written;
        }

        try
        {
            return await ShellAsync(Shell([.. launch.Command, file]), command.Timeout, cancellationToken);
        }
        finally
        {
            await _commandExecutor.ExecuteAsync(Shell(["rm", "-f", file]), _containerId, CancellationToken.None);
        }
    }

    private async Task<CommandResult> InstallPackagesAsync(InstallPackagesCommand command, CancellationToken cancellationToken) =>
        CodeLaunch.For(_config.Environment)?.Extension switch
        {
            ".py" => await ShellAsync(["python3", "-m", "pip", .. CodeLaunch.PipArguments(command)], cancellationToken),
            ".js" => await ShellAsync(["npm", .. CodeLaunch.NpmArguments(command)], cancellationToken),
            ".go" => await ShellAsync(["go", "get", .. command.Flags, .. command.Packages], cancellationToken),
            ".cs" when command.Packages.Count > 0 => await AddNuGetPackagesAsync(command, cancellationToken),
            ".cs" => await ShellAsync(["dotnet", "restore", .. command.Flags], cancellationToken),
            _ => CommandResult.Fail($"No package manager is known for a '{_config.Environment}' session")
        };

    /// <summary>dotnet adds one package at a time, to the project in the workspace.</summary>
    private async Task<CommandResult> AddNuGetPackagesAsync(InstallPackagesCommand command, CancellationToken cancellationToken)
    {
        CommandResult? result = null;
        foreach (var package in command.Packages)
        {
            result = await ShellAsync(["dotnet", "add", "package", package, .. command.Flags], cancellationToken);
            if (!result.Success)
            {
                break;
            }
        }

        return result!;
    }

    private Task<CommandResult> ShellAsync(List<string> command, CancellationToken cancellationToken) => ShellAsync(Shell(command), null, cancellationToken);

    private static ExecuteShellCommand Shell(List<string> command) => new() { CommandName = command[0], Args = command[1..] };

    /// <summary>Runs a command for as long as <paramref name="timeoutSeconds"/> allows, or else the session.</summary>
    private async Task<CommandResult> ShellAsync(ExecuteShellCommand command, int? timeoutSeconds, CancellationToken cancellationToken)
    {
        if ((timeoutSeconds ?? _config.ResourceLimits?.TimeoutSeconds) is not { } seconds)
        {
            return await _commandExecutor.ExecuteAsync(command, _containerId, cancellationToken);
        }

        // The time is kept in the container: ending the exec from outside would leave the
        // process running there. How a stopped command exits differs between images, so
        // the clock says whether it was stopped.
        var limited = new ExecuteShellCommand
        {
            CommandName = "timeout",
            Args = ["-k", "5", seconds.ToString(CultureInfo.InvariantCulture), command.CommandName, .. command.Args],
            WorkingDirectory = command.WorkingDirectory,
            Environment = command.Environment,
        };
        var result = await _commandExecutor.ExecuteAsync(limited, _containerId, cancellationToken);
        return !result.Success && result.DurationMs >= seconds * 1000L
            ? CommandResult.Fail($"Execution timeout ({seconds}s)", result.DurationMs)
            : result;
    }

    public async Task<EnvironmentState> GetStateAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(_containerId))
        {
            return EnvironmentState.Stopped;
        }

        try
        {
            var container = await _docker.Containers.InspectContainerAsync(_containerId, cancellationToken);

            if (container.State?.Running == true)
            {
                return State; // 현재 상태 유지
            }
            else
            {
                return EnvironmentState.Stopped;
            }
        }
        catch
        {
            return EnvironmentState.Error;
        }
    }

    public async Task CleanupAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(_containerId))
        {
            return;
        }

        try
        {
            // Killed, not stopped: nothing in a sandbox outlives it, and its first process ignores the
            // signal to stop, so every close would wait for the whole grace period.
            await _docker.Containers.RemoveContainerAsync(
                _containerId,
                new ContainerRemoveParameters { Force = true },
                cancellationToken);

            State = EnvironmentState.Stopped;
        }
        catch
        {
            // 컨테이너가 이미 없을 수 있음
            State = EnvironmentState.Stopped;
        }

        // After the sandbox: a network goes only when nothing is attached to it.
        await DockerSessionServices.RemoveAllAsync(_docker, _containerId, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await CleanupAsync();
    }

    public async Task<ResourceUsage> GetCurrentUsageAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(_containerId))
        {
            return new ResourceUsage(); // 빈 객체 반환
        }

        try
        {
            // stream=false 로 스냅샷 하나만 받는다. 라이브러리가 JSON을 풀어 IProgress로 넘겨주므로
            // 직접 파싱하지 않는다.
            var snapshot = new LatestStats();
            await _docker.Containers.GetContainerStatsAsync(
                _containerId,
                new ContainerStatsParameters { Stream = false },
                snapshot,
                cancellationToken);

            if (snapshot.Value is not { } stats)
            {
                return new ResourceUsage(); // 빈 객체 반환
            }

            // Memory
            var memory = stats.MemoryStats;
            var memoryUsage = memory?.Usage ?? 0;
            var memoryLimit = memory?.Limit ?? 0;
            var memoryPercent = memoryLimit > 0 ? (double)memoryUsage / memoryLimit : 0;

            // CPU — 이전 스냅샷 대비 델타. 카운터가 되감긴 경우(델타 음수)는 0으로 본다.
            var cpu = stats.CPUStats;
            var preCpu = stats.PreCPUStats;
            var totalUsage = cpu?.CPUUsage.TotalUsage ?? 0;
            var preTotalUsage = preCpu?.CPUUsage.TotalUsage ?? 0;
            var systemUsage = cpu?.SystemUsage ?? 0;
            var preSystemUsage = preCpu?.SystemUsage ?? 0;
            var cpuDelta = totalUsage > preTotalUsage ? totalUsage - preTotalUsage : 0;
            var systemDelta = systemUsage > preSystemUsage ? systemUsage - preSystemUsage : 0;
            var cpuCount = cpu?.OnlineCPUs is > 0 and var online ? online : 1u;
            var cpuPercent = systemDelta > 0 ? (double)cpuDelta / systemDelta * cpuCount * 100.0 : 0;

            // Disk I/O
            var blkio = stats.BlkioStats?.IoServiceBytesRecursive;
            var diskRead = blkio?.Where(x => x.Op == "read").Sum(x => (long)x.Value) ?? 0;
            var diskWrite = blkio?.Where(x => x.Op == "write").Sum(x => (long)x.Value) ?? 0;

            // Network I/O
            var networkRx = stats.Networks?.Values.Sum(x => (long)x.RxBytes) ?? 0;
            var networkTx = stats.Networks?.Values.Sum(x => (long)x.TxBytes) ?? 0;

            // PIDs
            var pidsCount = (int)(stats.PidsStats?.Current ?? 0);

            var usage = new ResourceUsage
            {
                Timestamp = DateTime.UtcNow,
                MemoryUsageBytes = (long)memoryUsage,
                MemoryPeakBytes = (long)(memory?.MaxUsage ?? 0),
                MemoryUsagePercent = memoryPercent,
                CpuUsageNanoseconds = (long)totalUsage,
                CpuUsagePercent = cpuPercent,
                CpuThrottledMicroseconds = (long)(cpu?.ThrottlingData?.ThrottledTime ?? 0) / 1000,
                DiskReadBytes = diskRead,
                DiskWriteBytes = diskWrite,
                NetworkRxBytes = networkRx,
                NetworkTxBytes = networkTx,
                ProcessCount = pidsCount
            };

            _usageHistory.Record(usage);
            return usage;
        }
        catch
        {
            return new ResourceUsage(); // 빈 객체 반환
        }
    }

    /// <summary>
    /// <c>stream=false</c> 호출이 넘겨주는 단 하나의 스냅샷을 동기적으로 받아 둔다.
    /// <see cref="Progress{T}"/>는 콜백을 SynchronizationContext에 비동기로 올리므로
    /// await가 끝난 뒤에도 값이 아직 없을 수 있다 — 그래서 직접 구현한다.
    /// </summary>
    private sealed class LatestStats : IProgress<ContainerStatsResponse>
    {
        public ContainerStatsResponse? Value { get; private set; }

        public void Report(ContainerStatsResponse value) => Value = value;
    }

    /// <summary>
    /// 리소스 제한 위반 확인 (Phase 8.1)
    /// </summary>
    public async Task<ResourceViolation?> CheckViolationsAsync(
        ResourceLimits limits,
        CancellationToken cancellationToken = default)
    {
        var usage = await GetCurrentUsageAsync(cancellationToken);

        // 메모리 제한 위반 확인
        if (limits.MemoryLimitBytes.HasValue && usage.MemoryUsageBytes > 0)
        {
            if (usage.MemoryUsageBytes > limits.MemoryLimitBytes.Value)
            {
                return new ResourceViolation
                {
                    Type = ResourceViolationType.MemoryLimit,
                    CurrentValue = usage.MemoryUsageBytes,
                    LimitValue = limits.MemoryLimitBytes.Value,
                    Severity = (double)usage.MemoryUsageBytes / limits.MemoryLimitBytes.Value - 1.0,
                    Message = $"Memory usage ({usage.MemoryUsageBytes} bytes) exceeds limit ({limits.MemoryLimitBytes.Value} bytes)",
                    ShouldTerminate = true
                };
            }

            // 메모리 경고 임계값 (80%)
            if (limits.MemoryWarningBytes.HasValue && usage.MemoryUsageBytes > limits.MemoryWarningBytes.Value)
            {
                return new ResourceViolation
                {
                    Type = ResourceViolationType.MemoryWarning,
                    CurrentValue = usage.MemoryUsageBytes,
                    LimitValue = limits.MemoryWarningBytes.Value,
                    Severity = 0.5,
                    Message = $"Memory usage ({usage.MemoryUsageBytes} bytes) exceeds warning threshold ({limits.MemoryWarningBytes.Value} bytes)",
                    ShouldTerminate = false
                };
            }
        }

        // 위반 없음
        return null;
    }

    /// <summary>
    /// 리소스 사용 이력 조회 (Phase 8.1)
    /// GetCurrentUsageAsync 가 성공적으로 측정한 스냅샷이 고정 용량으로 누적된다.
    /// </summary>
    public Task<List<ResourceUsage>> GetUsageHistoryAsync(
        int count = 10,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_usageHistory.Recent(count));
    }

    /// <summary>
    /// 리소스 사용량 조회 (IExecutionEnvironment 인터페이스 구현)
    /// GetCurrentUsageAsync()를 호출하여 결과를 nullable로 반환
    /// </summary>
    public async Task<ResourceUsage?> GetResourceUsageAsync(CancellationToken cancellationToken = default)
    {
        var usage = await GetCurrentUsageAsync(cancellationToken);

        // 빈 ResourceUsage 객체인 경우 null 반환
        if (usage.MemoryUsageBytes == 0 && usage.CpuUsagePercent == 0)
        {
            return null;
        }

        return usage;
    }

    /// <summary>
    /// ResourceLimits·PermissionSettings에서 Docker HostConfig 생성 (Phase 6.2)
    /// </summary>
    internal static HostConfig BuildHostConfig(ResourceLimits? limits, PermissionSettings? permissions, DockerRuntimeOptions options)
    {
        var hostConfig = new HostConfig
        {
            // 네트워크는 호출자가 PermissionSettings.AllowNet 으로 명시적으로 허용한 경우에만 열린다.
            // Permissions 자체를 넘기지 않은 호출자는 격리를 의도한 것으로 보고 차단을 유지한다
            // (SessionManager 는 SecurityConfig.SandboxDisableNetwork 를 뒤집어 이 값을 채운다).
            NetworkMode = permissions?.AllowNet == true ? "bridge" : "none",
            AutoRemove = false,
            CapDrop = ["ALL"],
            CapAdd = options.KeepCapabilities,
            SecurityOpt = options.AllowPrivilegeEscalation ? [] : ["no-new-privileges"],
            PidsLimit = limits?.MaxProcesses ?? options.DefaultMaxProcesses,
            // Docker takes 0 as no limit.
            Memory = limits?.MemoryLimitBytes ?? options.DefaultMemoryLimitMB * 1024 * 1024 ?? 0
        };

        if (limits == null)
        {
            return hostConfig;
        }

        // === Memory Limits ===
        if (limits.MemoryReservationBytes.HasValue)
        {
            hostConfig.MemoryReservation = limits.MemoryReservationBytes.Value;
        }

        if (limits.MemorySwapLimitBytes.HasValue)
        {
            hostConfig.MemorySwap = limits.MemorySwapLimitBytes.Value;
        }

        // === CPU Limits ===
        if (limits.CpuShares.HasValue)
        {
            hostConfig.CPUShares = limits.CpuShares.Value;
        }

        if (limits.CpuQuotaMicroseconds.HasValue)
        {
            hostConfig.CPUQuota = limits.CpuQuotaMicroseconds.Value;
        }

        if (limits.CpuPeriodMicroseconds.HasValue)
        {
            hostConfig.CPUPeriod = limits.CpuPeriodMicroseconds.Value;
        }

        if (limits.CpuCount.HasValue)
        {
            // NanoCPUs = CPU count * 1e9
            hostConfig.NanoCPUs = (long)(limits.CpuCount.Value * 1_000_000_000);
        }

        // === Disk I/O Limits ===
        if (limits.DiskReadBytesPerSec.HasValue || limits.DiskWriteBytesPerSec.HasValue)
        {
            // 모든 디바이스에 적용 (major:minor = 0:0)
            var devicePath = "/dev/sda"; // 기본 디스크 (환경에 따라 다를 수 있음)

            if (limits.DiskReadBytesPerSec.HasValue)
            {
                hostConfig.BlkioDeviceReadBps = new List<ThrottleDevice>
                {
                    new ThrottleDevice
                    {
                        Path = devicePath,
                        Rate = (ulong)limits.DiskReadBytesPerSec.Value
                    }
                };
            }

            if (limits.DiskWriteBytesPerSec.HasValue)
            {
                hostConfig.BlkioDeviceWriteBps = new List<ThrottleDevice>
                {
                    new ThrottleDevice
                    {
                        Path = devicePath,
                        Rate = (ulong)limits.DiskWriteBytesPerSec.Value
                    }
                };
            }
        }

        // === File Descriptor Limits ===
        if (limits.MaxFileDescriptors.HasValue)
        {
            hostConfig.Ulimits = new List<Ulimit>
            {
                new Ulimit
                {
                    Name = "nofile",
                    Soft = limits.MaxFileDescriptors.Value,
                    Hard = limits.MaxFileDescriptors.Value
                }
            };
        }

        return hostConfig;
    }

    /// <summary>
    /// 세션이 이미지를 지정했으면 그것을, 아니면 언어의 기본 이미지를 고른다. 허용되지 않은 지정은
    /// 거절한다 — 조용히 기본 이미지로 열면 호출자는 자기 이미지에서 돌고 있다고 믿게 된다.
    /// </summary>
    private static string SelectImage(RuntimeConfig config, DockerRuntimeOptions options)
    {
        if (!string.IsNullOrWhiteSpace(config.Image))
        {
            return options.AllowSessionImage
                ? config.Image
                : throw new InvalidOperationException(
                    $"The session asked for the image '{config.Image}', but this Docker runtime does not let a session "
                    + $"choose its image ({nameof(DockerRuntimeOptions)}.{nameof(DockerRuntimeOptions.AllowSessionImage)} is off).");
        }

        if (!LanguageCatalog.TryResolve(config.Environment, out var language))
        {
            throw new NotSupportedException($"Environment not supported: {config.Environment}");
        }

        return options.ImageFor(language);
    }
}
