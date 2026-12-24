using CodeBeaker.Commands.Models;
using CodeBeaker.Core.Models;

namespace CodeBeaker.Core.Interfaces;

/// <summary>
/// 세션 관리자 인터페이스
/// </summary>
public interface ISessionManager
{
    /// <summary>
    /// 세션 생성
    /// </summary>
    Task<Session> CreateSessionAsync(SessionConfig config, CancellationToken cancellationToken = default);

    /// <summary>
    /// 세션 조회
    /// </summary>
    Task<Session?> GetSessionAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 세션에서 명령 실행
    /// </summary>
    Task<CommandResult> ExecuteInSessionAsync(
        string sessionId,
        Command command,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Unpacks a tar archive into a directory of the session — a checkout, a data set, a build's
    /// output — without holding it in memory. It counts as one command of the session.
    /// </summary>
    /// <param name="archive">The archive, from its current position to its end, uncompressed. It has to be seekable.</param>
    /// <param name="destination">A path as commands take them; made when it does not exist.</param>
    Task<CommandResult> ImportArchiveAsync(
        string sessionId,
        Stream archive,
        string destination = "/workspace",
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 세션 종료
    /// </summary>
    Task CloseSessionAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 모든 세션 목록 조회
    /// </summary>
    Task<List<Session>> ListSessionsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 만료된 세션 정리
    /// </summary>
    Task CleanupExpiredSessionsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 세션의 리소스 사용량 조회 (Phase 8.1)
    /// IResourceMonitor를 구현한 런타임만 지원
    /// </summary>
    Task<ResourceUsage?> GetSessionResourceUsageAsync(string sessionId, CancellationToken cancellationToken = default);
}
