using CodeBeaker.Core.Interfaces;

namespace CodeBeaker.Core.Models;

/// <summary>
/// 실행 세션 (Multi-Runtime 지원)
/// </summary>
public sealed class Session
{
    /// <summary>
    /// 세션 ID
    /// </summary>
    public string SessionId { get; set; } = string.Empty;

    /// <summary>
    /// Runtime-issued identifier of the execution environment backing this
    /// session. Every runtime sets it: the Docker runtime uses the container
    /// id, process-based runtimes use their own synthetic id. It is the key
    /// <see cref="IReconnectableRuntime.ReconnectEnvironmentAsync"/> receives,
    /// so a runtime must issue a value that survives the API process.
    /// </summary>
    public string EnvironmentId { get; set; } = string.Empty;

    /// <summary>
    /// 사용 중인 런타임 타입
    /// </summary>
    public RuntimeType RuntimeType { get; set; }

    /// <summary>
    /// 실행 환경 인스턴스 (내부 사용)
    /// </summary>
    internal IExecutionEnvironment? Environment { get; set; }

    /// <summary>
    /// 이 세션이 받는 명령의 종류. 실행 환경이 없는 세션(다른 인스턴스가 만들었고 아직 다시 잇지 않은 것)은 비어 있다.
    /// </summary>
    public IReadOnlyList<string> SupportedCommands => Environment?.SupportedCommands ?? [];

    /// <summary>
    /// 언어
    /// </summary>
    public string Language { get; set; } = string.Empty;

    /// <summary>
    /// 생성 시각
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// 마지막 활동 시각
    /// </summary>
    public DateTime LastActivity { get; set; }

    /// <summary>
    /// 세션 상태
    /// </summary>
    public SessionState State { get; set; }

    /// <summary>
    /// 세션 설정
    /// </summary>
    public SessionConfig Config { get; set; } = new();

    /// <summary>
    /// 메타데이터
    /// </summary>
    public Dictionary<string, object> Metadata { get; set; } = new();

    /// <summary>
    /// 실행 횟수
    /// </summary>
    public int ExecutionCount { get; set; }

    /// <summary>
    /// 세션이 만료되었는지 확인
    /// </summary>
    public bool IsExpired(DateTime now)
    {
        var idleTime = now - LastActivity;
        var lifetime = now - CreatedAt;

        return idleTime.TotalMinutes > Config.IdleTimeoutMinutes ||
               lifetime.TotalMinutes > Config.MaxLifetimeMinutes;
    }

    /// <summary>
    /// 활동 시각 업데이트
    /// </summary>
    public void UpdateActivity()
    {
        LastActivity = DateTime.UtcNow;
        ExecutionCount++;

        if (State == SessionState.Idle)
        {
            State = SessionState.Active;
        }
    }
}
