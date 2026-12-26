using System.Text.Json.Serialization;
using CodeBeaker.Core.Interfaces;
using CodeBeaker.Core.Runtime;

namespace CodeBeaker.Core.Models;

/// <summary>
/// 세션 설정
/// </summary>
public sealed class SessionConfig
{
    /// <summary>
    /// 언어 (python, javascript, go, csharp, deno, typescript)
    /// </summary>
    [JsonPropertyName("language")]
    public string Language { get; set; } = string.Empty;

    /// <summary>
    /// 런타임 선택 기준 (Security, Speed, Memory)
    /// null이면 Security — 가장 강하게 격리하는 런타임
    /// </summary>
    [JsonPropertyName("runtimePreference")]
    public RuntimePreference? RuntimePreference { get; set; }

    /// <summary>
    /// 특정 런타임 타입 강제 지정 (선택적)
    /// null이면 RuntimePreference에 따라 자동 선택
    /// </summary>
    [JsonPropertyName("runtimeType")]
    public RuntimeType? RuntimeType { get; set; }

    /// <summary>
    /// 언어의 기본 이미지 대신 쓸 Docker 이미지 (선택적). 지정하면 세션은 Docker 런타임에서 열리고,
    /// Docker 런타임이 세션의 이미지 지정을 허용하도록 설정돼 있지 않으면 거절된다.
    /// </summary>
    [JsonPropertyName("dockerImage")]
    public string? DockerImage { get; set; }

    /// <summary>
    /// 유휴 타임아웃 (분)
    /// </summary>
    [JsonPropertyName("idleTimeoutMinutes")]
    public int IdleTimeoutMinutes { get; set; } = 30;

    /// <summary>
    /// 최대 생명주기 (분)
    /// </summary>
    [JsonPropertyName("maxLifetimeMinutes")]
    public int MaxLifetimeMinutes { get; set; } = 120;

    /// <summary>
    /// 메모리 제한 (MB)
    /// </summary>
    [JsonPropertyName("memoryLimitMB")]
    public long? MemoryLimitMB { get; set; }

    /// <summary>
    /// CPU 제한 (shares)
    /// </summary>
    [JsonPropertyName("cpuShares")]
    public long? CpuShares { get; set; }

    /// <summary>
    /// 명령 하나가 돌 수 있는 시간 (초). 명령이 스스로 정하면 그것을 따른다.
    /// null이면 런타임의 기본 — 호스트에서 도는 런타임은 5분, Docker는 제한 없음
    /// </summary>
    [JsonPropertyName("commandTimeoutSeconds")]
    public int? CommandTimeoutSeconds { get; set; }

    /// <summary>
    /// Security configuration
    /// Phase 11: Production Hardening
    /// </summary>
    [JsonPropertyName("security")]
    public SecurityConfig Security { get; set; } = new();
}
