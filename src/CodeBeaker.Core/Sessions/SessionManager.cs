using System.Collections.Concurrent;
using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Models;
using CodeBeaker.Core.Runtime;
using CodeBeaker.Core.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeBeaker.Core.Sessions;

/// <summary>
/// 세션 관리자 (Multi-Runtime 지원 + 분산 스토리지)
/// </summary>
public sealed class SessionManager : ISessionManager
{
    private readonly ISessionStore _sessionStore;
    private readonly ConcurrentDictionary<string, IExecutionEnvironment> _activeEnvironments = new();
    private readonly RuntimeSelector _runtimeSelector;
    private readonly ILoggerFactory _loggers;

    /// <param name="loggers">Where refusals and, for a session that asks for it, the record of its
    /// commands are written.</param>
    public SessionManager(
        ISessionStore sessionStore,
        IEnumerable<IExecutionRuntime> runtimes,
        ILoggerFactory? loggers = null)
    {
        _loggers = loggers ?? NullLoggerFactory.Instance;
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
        _runtimeSelector = new RuntimeSelector(runtimes);
    }

    /// <summary>
    /// 세션 생성 (Multi-Runtime 지원 + 분산 락)
    /// </summary>
    public async Task<Session> CreateSessionAsync(
        SessionConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config.Security);
        InputValidator.ValidateConfig(config.Security);
        if (config.CommandTimeoutSeconds is <= 0)
        {
            throw new ArgumentException("commandTimeoutSeconds must be more than 0. Leave it out for the runtime's own limit.", nameof(config));
        }

        var sessionId = Guid.NewGuid().ToString("N");

        // 분산 락 획득
        await using var lockHandle = await _sessionStore.AcquireLockAsync(
            $"create:{sessionId}",
            TimeSpan.FromSeconds(10),
            cancellationToken);

        if (lockHandle == null)
        {
            throw new InvalidOperationException("Failed to acquire lock for session creation");
        }

        // 1. 런타임 선택 — 이미지를 지정한 세션은 그 이미지를 쓰는 유일한 런타임에서만 연다.
        // 다른 런타임은 지정을 무시하므로, 호출자가 고른 환경이 아닌 곳에서 돌게 된다.
        var runtimeType = config.RuntimeType;
        if (!string.IsNullOrWhiteSpace(config.DockerImage))
        {
            if (runtimeType is { } requested && requested != RuntimeType.Docker)
            {
                throw new ArgumentException(
                    $"A session that names a Docker image runs on the Docker runtime, but {requested} was requested.",
                    nameof(config));
            }

            runtimeType = RuntimeType.Docker;
        }

        IExecutionRuntime runtime;
        if (runtimeType.HasValue)
        {
            // 특정 런타임 강제 지정
            runtime = await _runtimeSelector.SelectByTypeAsync(
                runtimeType.Value,
                config.Language,
                cancellationToken)
                ?? throw new InvalidOperationException(
                    $"Runtime {runtimeType.Value} not available for {config.Language}");
        }
        else
        {
            // 자동 선택 (Preference 기반)
            runtime = await _runtimeSelector.SelectBestRuntimeAsync(
                config.Language,
                config.RuntimePreference,
                cancellationToken)
                ?? throw new InvalidOperationException(
                    $"No runtime available for {config.Language}. The session gets the most isolated runtime registered for the language, "
                    + "and a weaker one only when it asks with runtimeType or runtimePreference.");
        }

        // 2. RuntimeConfig 생성
        var runtimeConfig = BuildRuntimeConfig(config, sessionId);

        // 3. 실행 환경 생성
        var environment = Secure(await runtime.CreateEnvironmentAsync(runtimeConfig, cancellationToken), config, runtimeConfig, sessionId);

        // 4. Session 생성
        var session = new Session
        {
            SessionId = sessionId,
            EnvironmentId = environment.EnvironmentId,
            RuntimeType = runtime.Type,
            Environment = environment,
            Language = config.Language,
            CreatedAt = DateTime.UtcNow,
            LastActivity = DateTime.UtcNow,
            State = SessionState.Active,
            Config = config
        };

        // 환경 캐싱 (메모리에만 유지)
        _activeEnvironments[sessionId] = environment;

        // 세션 데이터 저장 (분산 스토리지)
        var sessionData = SessionMapper.ToSessionData(session);
        await _sessionStore.SaveSessionAsync(sessionData, cancellationToken);

        return session;
    }

    /// <summary>
    /// 세션 조회 (분산 스토리지 + Environment 재구성)
    /// </summary>
    public async Task<Session?> GetSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        // 1. 스토리지에서 세션 데이터 조회
        var sessionData = await _sessionStore.GetSessionAsync(sessionId, cancellationToken);
        if (sessionData == null)
        {
            return null;
        }

        // 2. SessionData → Session 변환
        var session = SessionMapper.FromSessionData(sessionData);

        // 3. Environment 재구성 (캐시 확인 후)
        if (!_activeEnvironments.TryGetValue(sessionId, out var environment))
        {
            // 캐시에 없으면 재구성 (다른 API 인스턴스에서 생성된 경우)
            try
            {
                environment = await ReconstructEnvironmentAsync(session, cancellationToken);
            }
            catch
            {
                // 지금은 확인할 수 없다(데몬 미기동 등). 상태를 건드리지 않고 그대로 돌려준다 —
                // 일시적 장애를 근거로 세션 기록을 없애면 복구 가능한 세션이 사라진다.
                session.Environment = null;
                return session;
            }

            if (environment == null)
            {
                // 되살릴 환경이 확실히 없다. 여기서 상태를 맞춰 주지 않으면 저장소에는
                // Active/Idle 인 세션이 남고, 실제로는 실행할 수 없는데도 목록에는 살아 있는
                // 것으로 계속 보고된다(다중 인스턴스에서는 TTL 이 유일한 청소 수단이 된다).
                return await ReconcileDeadSessionAsync(session, cancellationToken);
            }

            _activeEnvironments[sessionId] = environment;
        }

        session.Environment = environment;
        return session;
    }

    /// <summary>
    /// 환경이 사라진 세션을 기록상으로도 종료 처리한다. 컨테이너를 정리할 대상이
    /// 이미 없으므로 <see cref="CloseSessionAsync"/>와 달리 런타임에 손대지 않고
    /// 상태만 맞춘다.
    /// </summary>
    private async Task<Session> ReconcileDeadSessionAsync(Session session, CancellationToken cancellationToken)
    {
        session.State = SessionState.Closed;
        session.Environment = null;

        _activeEnvironments.TryRemove(session.SessionId, out _);
        await _sessionStore.RemoveSessionAsync(session.SessionId, cancellationToken);

        return session;
    }

    /// <summary>
    /// Environment 재구성 (다른 API 인스턴스에서 생성된 세션용)
    /// </summary>
    internal async Task<IExecutionEnvironment?> ReconstructEnvironmentAsync(
        Session session,
        CancellationToken cancellationToken)
    {
        // 되살릴 대상 식별자가 없으면 재연결할 것도 없다.
        if (string.IsNullOrEmpty(session.EnvironmentId))
        {
            return null;
        }

        var runtime = await _runtimeSelector.SelectByTypeAsync(
            session.RuntimeType,
            session.Language,
            cancellationToken);

        // 프로세스 기반 런타임은 API 프로세스와 수명을 같이 해 재연결이 불가능하다.
        // 이 인스턴스의 캐시에 없다면 그 환경은 두 번 다시 돌아오지 않는다 — 확실한 부재다.
        if (runtime is not IReconnectableRuntime reconnectable)
        {
            return null;
        }

        // 예외를 삼키지 않는다. null 은 "확실히 없다"만 뜻하고, 확인 자체가 불가능한
        // 사정은 호출자가 상태를 바꾸지 않도록 예외로 전달돼야 한다
        // (<see cref="IReconnectableRuntime.ReconnectEnvironmentAsync"/> 계약).
        var runtimeConfig = BuildRuntimeConfig(session.Config, session.SessionId);
        var environment = await reconnectable.ReconnectEnvironmentAsync(
            session.EnvironmentId, runtimeConfig, cancellationToken);

        return environment is null ? null : Secure(environment, session.Config, runtimeConfig, session.SessionId);
    }

    /// <summary>
    /// The environment with the session's security settings in force. A new one and a reconnected one
    /// both pass here, so no session runs without them.
    /// </summary>
    private SecurityEnhancedEnvironment Secure(
        IExecutionEnvironment environment, SessionConfig config, RuntimeConfig runtimeConfig, string sessionId)
    {
        var audit = new AuditLogger(_loggers.CreateLogger<AuditLogger>(), config.Security);
        return new SecurityEnhancedEnvironment(
            environment,
            config.Security,
            new RateLimiter(config.Security, audit),
            audit,
            _loggers.CreateLogger<SecurityEnhancedEnvironment>(),
            // A container has its own files; there the workspace is where the runtime mounts it.
            environment.RuntimeType == RuntimeType.Docker ? WorkspacePath.Virtual : runtimeConfig.WorkspaceDirectory,
            sessionId: sessionId);
    }

    /// <summary>
    /// SessionConfig에서 RuntimeConfig를 만든다.
    /// 세션 생성과 재연결이 같은 설정을 받아야 하므로 한 곳에서만 만든다 —
    /// 재연결된 세션이 원래보다 느슨한 권한으로 살아나는 일이 없어야 한다.
    /// </summary>
    private static RuntimeConfig BuildRuntimeConfig(SessionConfig config, string sessionId)
    {
        // Permissions is honored only by DenoRuntime today (see its
        // CreateProcessStartInfo) and, since the Docker runtime learned to read
        // AllowNet, by the container network mode — other runtimes
        // (Native/Node/Python) can't enforce process-level permissions and
        // ignore this struct entirely.
        var security = config.Security;

        return new RuntimeConfig
        {
            Environment = config.Language,
            Image = config.DockerImage,
            WorkspaceDirectory = Path.Combine(
                Path.GetTempPath(),
                $"codebeaker-{sessionId}"),
            ResourceLimits = new ResourceLimits
            {
                MemoryLimitMB = config.MemoryLimitMB,
                CpuShares = config.CpuShares,
                TimeoutSeconds = config.CommandTimeoutSeconds
            },
            Permissions = new PermissionSettings
            {
                // Always the workspace and nothing else, whatever SandboxRestrictFilesystem says:
                // the permissions name paths, and there is none for "everywhere". Not the host's
                // temporary directory either — the other sessions' workspaces are in it.
                AllowRead = [WorkspacePath.Virtual],
                AllowWrite = [WorkspacePath.Virtual],
                AllowNet = !security.SandboxDisableNetwork,
                AllowEnv = false,
                AllowRun = !security.SandboxDisableShellCommands
            }
        };
    }


    /// <summary>
    /// 세션에서 명령 실행 (Multi-Runtime + 분산 스토리지)
    /// </summary>
    public Task<CommandResult> ExecuteInSessionAsync(
        string sessionId,
        Command command,
        CancellationToken cancellationToken = default) =>
        InSessionAsync(sessionId, environment => environment.ExecuteAsync(command, cancellationToken), cancellationToken);

    /// <inheritdoc/>
    public Task<CommandResult> ImportArchiveAsync(
        string sessionId,
        Stream archive,
        string destination = WorkspacePath.Virtual,
        CancellationToken cancellationToken = default)
    {
        if (!archive.CanSeek)
        {
            throw new ArgumentException("The archive has to be seekable: its length is needed before it is sent.", nameof(archive));
        }

        return InSessionAsync(
            sessionId, environment => environment.ImportArchiveAsync(archive, destination, cancellationToken), cancellationToken);
    }

    private async Task<CommandResult> InSessionAsync(
        string sessionId,
        Func<IExecutionEnvironment, Task<CommandResult>> work,
        CancellationToken cancellationToken)
    {
        // 1. 세션 조회 (분산 스토리지)
        var session = await GetSessionAsync(sessionId, cancellationToken);
        if (session == null)
        {
            throw new InvalidOperationException($"Session not found: {sessionId}");
        }

        if (session.State == SessionState.Closed || session.State == SessionState.Closing)
        {
            throw new InvalidOperationException($"Session is closed: {sessionId}");
        }

        if (session.Environment == null)
        {
            throw new InvalidOperationException($"Session environment is null: {sessionId}");
        }

        if (InputValidator.ValidateSessionLimits(session, session.Config.Security) is { IsValid: false } limit)
        {
            return CommandResult.Fail(limit.ErrorMessage!);
        }

        // 2. 활동 업데이트 (분산 스토리지)
        await _sessionStore.UpdateActivityAsync(sessionId, cancellationToken);

        // 3. 명령 실행
        var result = await work(session.Environment);

        // 4. 실행 횟수와 상태를 반영해 저장.
        //    ExecutionCount 는 첫 실행에서만 일어나는 Active→Idle 전이와 달리 매 실행마다
        //    바뀌므로, 저장을 상태 전이 조건 안에 두면 두 번째 실행부터는 기록되지 않는다.
        session.ExecutionCount++;
        if (session.State == SessionState.Active)
        {
            session.State = SessionState.Idle;
        }
        await _sessionStore.SaveSessionAsync(
            SessionMapper.ToSessionData(session), cancellationToken);

        return result;
    }

    /// <summary>
    /// 세션 종료 (Multi-Runtime + 분산 스토리지)
    /// </summary>
    public async Task CloseSessionAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        // 1. 세션 조회
        var session = await GetSessionAsync(sessionId, cancellationToken);
        if (session == null)
        {
            return;
        }

        session.State = SessionState.Closing;

        try
        {
            // The runtime that opened the environment knows everything that belongs to it.
            if (session.Environment != null)
            {
                await session.Environment.DisposeAsync();
            }

            session.State = SessionState.Closed;
        }
        catch
        {
            // 환경이 이미 정리되었을 수 있음
            session.State = SessionState.Closed;
        }
        finally
        {
            // 2. 환경 캐시 제거
            _activeEnvironments.TryRemove(sessionId, out _);

            // 3. 스토리지에서 삭제
            await _sessionStore.RemoveSessionAsync(sessionId, cancellationToken);
        }
    }

    /// <summary>
    /// 모든 세션 목록 (분산 스토리지)
    /// </summary>
    public async Task<List<Session>> ListSessionsAsync(CancellationToken cancellationToken = default)
    {
        // 1. 스토리지에서 모든 세션 데이터 조회
        var sessionDataList = await _sessionStore.ListSessionsAsync(cancellationToken);

        // 2. SessionData → Session 변환
        var sessions = new List<Session>();
        foreach (var sessionData in sessionDataList)
        {
            var session = SessionMapper.FromSessionData(sessionData);

            // Environment는 캐시에서 가져오기 (있으면)
            if (_activeEnvironments.TryGetValue(session.SessionId, out var environment))
            {
                session.Environment = environment;
            }

            sessions.Add(session);
        }

        return sessions;
    }

    /// <summary>
    /// 만료된 세션 정리 (분산 스토리지)
    /// </summary>
    public async Task CleanupExpiredSessionsAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;

        // 1. 모든 세션 조회
        var sessionDataList = await _sessionStore.ListSessionsAsync(cancellationToken);

        // 2. 만료된 세션 필터링
        var expiredSessions = sessionDataList
            .Where(s => s.IsExpired(now) && s.State != "Closed" && s.State != "Closing")
            .ToList();

        // 3. 만료된 세션 종료
        foreach (var sessionData in expiredSessions)
        {
            await CloseSessionAsync(sessionData.SessionId, cancellationToken);
        }
    }

    /// <summary>
    /// 세션의 리소스 사용량 조회 (Phase 8.1)
    /// IResourceMonitor를 구현한 런타임만 지원
    /// </summary>
    public async Task<ResourceUsage?> GetSessionResourceUsageAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        // 1. 활성 Environment 조회
        if (!_activeEnvironments.TryGetValue(sessionId, out var environment))
        {
            // 환경이 캐시에 없으면 세션을 조회해서 재구성 시도
            var session = await GetSessionAsync(sessionId, cancellationToken);
            if (session?.Environment == null)
            {
                return null;
            }
            environment = session.Environment;
        }

        // 2. IResourceMonitor 구현 확인
        if (environment is not IResourceMonitor monitor)
        {
            // 리소스 모니터링을 지원하지 않는 런타임
            return null;
        }

        // 3. 리소스 사용량 조회
        try
        {
            return await monitor.GetCurrentUsageAsync(cancellationToken);
        }
        catch
        {
            // 리소스 조회 실패 시 null 반환
            return null;
        }
    }
}
