# CodeBeaker 아키텍처 설계 문서

> ⚠️ **Note**: This document describes the session/runtime core. The security
> layers added later are summarized in the project README; this document has
> not been rewritten around them.

---

## 개요

CodeBeaker는 **Multi-Runtime 지원 세션 기반 코드 실행 플랫폼**으로, WebSocket + JSON-RPC 2.0 프로토콜을 사용하여 실시간 양방향 통신을 제공합니다.

### 핵심 아키텍처 원칙

1. **Multi-Runtime Architecture**: 개발환경별 최적 런타임 자동 선택 (Docker, Deno, Bun 등)
2. **Stateful Execution**: 환경 재사용으로 50-75% 성능 향상
3. **Command Pattern**: Type-safe 명령 시스템
4. **Runtime Abstraction**: IExecutionRuntime 인터페이스 기반 확장 가능 설계
5. **JSON-RPC 2.0**: 표준 프로토콜 준수

---

## 시스템 아키텍처

### 전체 구조

```
┌─────────────────────────────────────────────────────────┐
│                    WebSocket Client                      │
│              (Browser / Node.js / Python)                │
└───────────────────────┬─────────────────────────────────┘
                        │
                        │ JSON-RPC 2.0 over WebSocket
                        ▼
┌─────────────────────────────────────────────────────────┐
│                  CodeBeaker API Server                   │
│                 (ASP.NET Core 8 + Kestrel)               │
│                                                           │
│  ┌────────────────────────────────────────────────────┐  │
│  │            WebSocket Handler                       │  │
│  │  - Connection management                           │  │
│  │  - Message framing                                 │  │
│  │  - Keep-alive (2min interval)                      │  │
│  └────────────────────┬───────────────────────────────┘  │
│                       │                                   │
│                       ▼                                   │
│  ┌────────────────────────────────────────────────────┐  │
│  │            JSON-RPC Router                         │  │
│  │  - Method dispatch (reflection-based)              │  │
│  │  - Request validation                              │  │
│  │  - Error handling                                  │  │
│  │  - Notification support                            │  │
│  └────────────────────┬───────────────────────────────┘  │
│                       │                                   │
│            ┌──────────┴──────────┐                        │
│            │                     │                        │
│            ▼                     ▼                        │
│  ┌──────────────────┐  ┌──────────────────┐              │
│  │ Session Handlers │  │ Metadata Handlers│              │
│  │ - create         │  │ - language.list  │              │
│  │ - execute        │  │ - initialize     │              │
│  │ - list           │  │                  │              │
│  │ - close          │  │                  │              │
│  └────────┬─────────┘  └──────────────────┘              │
│           │                                               │
│           ▼                                               │
│  ┌────────────────────────────────────────────────────┐  │
│  │              Session Manager                       │  │
│  │  - ConcurrentDictionary<string, Session>           │  │
│  │  - SemaphoreSlim for concurrency control           │  │
│  │  - Session lifecycle management                    │  │
│  │  - Auto cleanup (IdleTimeout: 30min)               │  │
│  └────────────────────┬───────────────────────────────┘  │
│                       │                                   │
│                       ▼                                   │
│  ┌────────────────────────────────────────────────────┐  │
│  │              Command Executor                      │  │
│  │  - Pattern matching dispatch                       │  │
│  │  - Docker API direct calls                         │  │
│  │  - 7 command types support                         │  │
│  └────────────────────┬───────────────────────────────┘  │
│                       │                                   │
│  ┌────────────────────┴───────────────────────────────┐  │
│  │          Background Services                       │  │
│  │  - SessionCleanupWorker (1min interval)            │  │
│  │  - Health check monitoring                         │  │
│  └────────────────────────────────────────────────────┘  │
└───────────────────────┬─────────────────────────────────┘
                        │
                        │ Docker API
                        ▼
┌─────────────────────────────────────────────────────────┐
│                    Docker Engine                         │
│                                                           │
│  ┌──────────────────────────────────────────────────┐   │
│  │  Session Containers (Long-running)               │   │
│  │  - sleep infinity (keep alive)                   │   │
│  │  - Filesystem persistence                        │   │
│  │  - Resource limits (processes: 4096)             │   │
│  │  - Network: open unless switched off             │   │
│  └──────────────────────────────────────────────────┘   │
│                                                           │
│  Runtime Images (ghcr.io/iyulab, tag v<version>):        │
│  - codebeaker-python         (Python 3.13)              │
│  - codebeaker-nodejs         (Node.js 24)               │
│  - codebeaker-golang         (Go 1.27)                  │
│  - codebeaker-dotnet         (.NET 11)                  │
└─────────────────────────────────────────────────────────┘
```

---

## Multi-Runtime Architecture (Phase 4)

### 개요

Phase 4에서 도입된 Multi-Runtime Architecture는 개발환경별로 가장 강하게 격리하는 런타임을 고르고, 청하면 더 가벼운 런타임을 씁니다.

### 런타임 타입

```csharp
public enum RuntimeType
{
    Docker,        // 컨테이너 기반 (강력한 격리)
    Deno,          // 프로세스 기반 (빠른 시작)
    Bun,           // 프로세스 기반 (초고속)
    NodeJs,        // 프로세스 기반 (호환성)
    Python,        // 프로세스 기반
    WebAssembly,   // WASM 기반 (극한 격리)
    V8Isolate,     // V8 격리 (경량)
    NativeProcess  // 네이티브 프로세스
}
```

### IExecutionRuntime 인터페이스

**핵심 추상화 계층**:

```csharp
public interface IExecutionRuntime
{
    string Name { get; }
    RuntimeType Type { get; }
    string[] SupportedEnvironments { get; }

    Task<bool> IsAvailableAsync(CancellationToken cancellationToken);
    Task<IExecutionEnvironment> CreateEnvironmentAsync(
        RuntimeConfig config,
        CancellationToken cancellationToken);
    RuntimeCapabilities GetCapabilities();
}

public interface IExecutionEnvironment : IAsyncDisposable
{
    string EnvironmentId { get; }
    RuntimeType RuntimeType { get; }
    EnvironmentState State { get; }

    Task<CommandResult> ExecuteAsync(Command command, CancellationToken ct);
    Task<EnvironmentState> GetStateAsync(CancellationToken ct);
    Task CleanupAsync(CancellationToken ct);
}
```

### RuntimeCapabilities 모델

**성능 특성 정의**:

```csharp
public sealed class RuntimeCapabilities
{
    public int StartupTimeMs { get; set; }       // 시작 시간
    public int MemoryOverheadMB { get; set; }    // 메모리 오버헤드
    public RuntimeIsolation Isolation { get; set; } // None · Permissions · Container
    public bool SupportsFilesystemPersistence { get; set; }
    public bool SupportsNetworkAccess { get; set; }
    public int MaxConcurrentExecutions { get; set; }
}
```

### RuntimeSelector 전략

**3가지 선택 전략**:

| 전략 | 기준 | 선택 알고리즘 |
|-----|------|--------------|
| Speed | 시작 속도 우선 | `MIN(StartupTimeMs)` |
| Security (기본값) | 가장 강한 격리만 | `MAX(Isolation)`. 쓸 수 없으면 고르지 않는다 |
| Memory | 메모리 최소화 | `MIN(MemoryOverheadMB)` |

```csharp
var selector = new RuntimeSelector(runtimes);

// 속도 우선 → Deno 선택
var runtime = await selector.SelectBestRuntimeAsync(
    "javascript", RuntimePreference.Speed);

// 정하지 않으면 보안 우선 → Docker 선택
var runtime = await selector.SelectBestRuntimeAsync("python");
```

### Deno Runtime 구현

**JavaScript/TypeScript용 경량 런타임**:

#### 특징
- **시작 시간**: 80ms (Docker 대비 25배 빠름)
- **메모리**: 30MB (Docker 대비 8배 적음)
- **격리**: Deno의 권한. 실행을 허락한 다른 프로그램까지 가두지는 않는다
- **TypeScript**: 네이티브 지원

#### 권한 시스템
```typescript
// RuntimeConfig에서 권한 설정
{
  "Permissions": {
    "AllowRead": ["/workspace"],
    "AllowWrite": ["/workspace"],
    "AllowNet": false,
    "AllowEnv": false
  }
}

// Deno CLI 인자로 변환
deno run \
  --no-prompt \
  --allow-read=/workspace \
  --allow-write=/workspace \
  script.ts
```

#### 지원 Command 타입
1. **ExecuteCodeCommand**: TypeScript/JavaScript 코드 직접 실행
2. **ExecuteShellCommand**: Shell 실행
3. **WriteFileCommand**: 파일 생성/수정
4. **ReadFileCommand**: 파일 읽기
5. **CreateDirectoryCommand**: 디렉토리 생성

### 성능 비교

#### JavaScript/TypeScript 실행

| 메트릭 | Docker Runtime | Deno Runtime | 개선 |
|--------|---------------|--------------|------|
| 시작 시간 | 2000ms | 80ms | **25배** |
| 메모리 | 250MB | 30MB | **8배** |
| 격리 | 컨테이너 | 권한 | 더 약함 |

#### AI 에이전트 시나리오
```
10번 연속 실행:
- Docker: ~3초 (환경 생성 오버헤드)
- Deno: ~1초 (빠른 프로세스 시작)
→ 3배 빠른 응답 속도
```

### 확장 가능성

**향후 추가 예정 런타임**:

1. **Bun Runtime**: JavaScript/TypeScript (Deno보다 빠름)
2. **Wasmer Runtime**: WebAssembly (극한 격리)
3. **V8 Isolate**: JavaScript (클라우드 엣지용)
4. **Native Process**: Go, Rust (컴파일 언어)

---

## 핵심 컴포넌트

### 1. Session Manager

**책임**: Stateful 컨테이너 생명주기 관리

#### 주요 기능
- **세션 생성**: Docker 컨테이너 시작 (`sleep infinity`)
- **세션 풀링**: `ConcurrentDictionary<string, Session>` 기반
- **명령 실행**: 기존 컨테이너 재사용
- **자동 정리**: IdleTimeout (30분), MaxLifetime (120분)

#### 세션 상태 머신
```
Creating → Active → Idle → Closing → Closed
    ↑        ↓       ↓        ↓
    └────────┴───────┴────────┘
       UpdateActivity()
```

#### 코드 구조
```csharp
public sealed class SessionManager : ISessionManager
{
    private readonly ConcurrentDictionary<string, Session> _sessions;
    private readonly DockerClient _docker;
    private readonly CommandExecutor _commandExecutor;
    private readonly SemaphoreSlim _lock;

    public async Task<Session> CreateSessionAsync(SessionConfig config)
    {
        // 1. Docker 컨테이너 생성 (sleep infinity)
        // 2. 컨테이너 시작
        // 3. Session 객체 생성 및 풀에 추가
        // 4. 세션 ID 반환
    }

    public async Task<CommandResult> ExecuteInSessionAsync(
        string sessionId, Command command)
    {
        // 1. 세션 조회
        // 2. 활동 시각 업데이트
        // 3. CommandExecutor로 명령 실행
        // 4. 세션 상태를 Idle로 전환
    }

    public async Task CleanupExpiredSessionsAsync()
    {
        // 1. 만료된 세션 필터링
        // 2. 각 세션에 대해 CloseSessionAsync() 호출
    }
}
```

---

### 2. Command Executor

**책임**: Docker API 직접 호출로 명령 실행

#### Command 타입 시스템

**11가지 Command 타입** (JSON 다형성). 아래 `type` 값이 와이어 판별자다:

| Command | `type` | 용도 |
|---------|--------|------|
| ExecuteCodeCommand | `execute` | 소스 코드 직접 실행 |
| ExecuteShellCommand | `shell` | Shell 실행 |
| WriteFileCommand | `write_file` | 파일 작성 |
| ReadFileCommand | `read_file` | 파일 읽기 |
| CreateDirectoryCommand | `create_dir` | 디렉토리 생성 |
| CopyFileCommand | `copy_file` | 파일 복사 |
| ListFilesCommand | `list_files` | 목록 조회 |
| InstallPackagesCommand | `install_packages` | 패키지 설치 |
| DiffCommand | `diff` | 차이 생성 |
| ApplyPatchCommand | `apply_patch` | 패치 적용 |
| StartServiceCommand | `start_service` | 세션 옆에 서비스 띄우기 |

**어느 런타임이든 같은 명령을 받는다.** `start_service`만 Docker 세션의 것이고, 패키지
관리자가 없는 Native 런타임은 `install_packages`를 받지 않는다.

| `type` | Docker | Python | Node | Deno | Bun | Native |
|--------|:------:|:------:|:----:|:----:|:---:|:------:|
| `shell` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| `execute` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| `write_file` · `read_file` · `create_dir` · `copy_file` · `list_files` · `diff` · `apply_patch` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| `install_packages` | ✅ | ✅ | ✅ | ✅ | ✅ | — |
| `start_service` | ✅ | — | — | — | — | — |

이 표를 외울 필요는 없다. 세션이 받는 명령은 `session.create` 응답의 `supportedCommands`
(.NET에서는 `Session.SupportedCommands`)에 있고, 받지 않는 명령은 받는 명령의 이름을 담은 오류로 거절된다.

#### JSON 다형성 구조
```csharp
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(WriteFileCommand), typeDiscriminator: "write_file")]
[JsonDerivedType(typeof(ReadFileCommand), typeDiscriminator: "read_file")]
// ... 위 표의 11개 타입
public abstract class Command
{
    public abstract string Type { get; }
    public string? Id { get; set; }
}
```

#### 실행 로직 (Pattern Matching)
```csharp
public async Task<CommandResult> ExecuteAsync(
    Command command, string containerId)
{
    return command switch
    {
        WriteFileCommand write => await ExecuteWriteFileAsync(write, containerId),
        ReadFileCommand read => await ExecuteReadFileAsync(read, containerId),
        ExecuteShellCommand shell => await ExecuteShellAsync(shell, containerId),
        // ... 그 런타임이 지원하는 나머지 타입
        _ => throw new NotSupportedException($"Command type {command.Type}")
    };
}

private async Task<CommandResult> ExecuteWriteFileAsync(
    WriteFileCommand cmd, string containerId)
{
    // Docker Exec API 사용 (shell 없이!)
    var execConfig = new ContainerExecCreateParameters
    {
        Cmd = new[] { "tee", cmd.Path },
        AttachStdin = true,
        AttachStdout = true
    };

    var execResponse = await _docker.Exec.ExecCreateContainerAsync(
        containerId, execConfig);

    using var stream = await _docker.Exec.StartAndAttachContainerExecAsync(
        execResponse.ID, false);

    var bytes = Encoding.UTF8.GetBytes(cmd.Content);
    await stream.WriteAsync(bytes, 0, bytes.Length);

    return CommandResult.Ok(new { path = cmd.Path, bytes = bytes.Length });
}
```

---

### 3. JSON-RPC Router

**책임**: 메서드 디스패칭 및 에러 처리

#### 메서드 등록 (Reflection-based)
```csharp
public sealed class JsonRpcRouter
{
    private readonly ConcurrentDictionary<string, IJsonRpcHandler> _handlers;

    public void RegisterHandler(IJsonRpcHandler handler)
    {
        _handlers[handler.Method] = handler;
    }

    public async Task<JsonRpcResponse?> ProcessRequestAsync(JsonRpcRequest request)
    {
        // 1. 요청 검증 (jsonrpc: "2.0", method 존재)
        // 2. Notification 처리 (id가 없으면 응답 없음)
        // 3. 메서드 실행
        // 4. 성공/실패 응답 반환
    }
}
```

#### 핸들러 인터페이스
```csharp
public interface IJsonRpcHandler
{
    string Method { get; }
    Task<object?> HandleAsync(object? @params, CancellationToken ct);
}
```

#### 등록된 메서드 (6개)
```
Metadata:
- initialize
- language.list

Session:
- session.create
- session.execute
- session.list
- session.close
```

---

### 4. Runtime System

**책임**: 언어별 실행 환경 제공

실행 경로는 두 층으로 나뉜다 — **언어 메타데이터**(`LanguageCatalog`)와 **실행 환경의 수명주기**(`IExecutionRuntime` / `IExecutionEnvironment`). 세션 기반 실행이 유일한 실행 모델이며, `SessionManager`가 후자를 구동한다.

#### LanguageCatalog — 언어 메타데이터
```csharp
public sealed record LanguageDescriptor(
    string Name,                    // "python"
    string DisplayName,             // "Python"
    string Version,                 // 샌드박스 이미지가 제공하는 버전
    IReadOnlyList<string> Aliases,  // ["python", "py", "python3"]
    string ImageName);              // "codebeaker-python" — 레지스트리와 태그는 DockerRuntimeOptions

public static class LanguageCatalog
{
    public static IReadOnlyList<LanguageDescriptor> All { get; }
    public static IReadOnlyList<string> Names { get; }      // 정규 이름
    public static IReadOnlyList<string> AllNames { get; }   // 정규 이름 + 별칭
    public static bool TryResolve(string? nameOrAlias, out LanguageDescriptor language);
    public static LanguageDescriptor Resolve(string nameOrAlias);
    public static bool IsSupported(string? nameOrAlias);
}
```

지원 언어의 **단일 출처**다. 실행 방법을 여기서 기술하지 않는다 — 명령 조립은 `CodeBeaker.Commands`가, 실행은 아래 실행 환경이 맡는다. REST `/api/language`, JSON-RPC `language.list` / `initialize`, 그리고 `DockerRuntime`의 이미지 선택과 `SupportedEnvironments`가 전부 이 표를 읽으므로 언어를 추가하거나 별칭을 바꾸는 일은 이 표 한 곳에서 끝난다.

#### IExecutionRuntime — 실행 환경 생성
```csharp
public interface IExecutionRuntime
{
    string Name { get; }                       // "docker", "deno", "bun"
    RuntimeType Type { get; }
    string[] SupportedEnvironments { get; }

    Task<bool> IsAvailableAsync(CancellationToken ct = default);
    Task<IExecutionEnvironment> CreateEnvironmentAsync(RuntimeConfig config, CancellationToken ct = default);
    RuntimeCapabilities GetCapabilities();
}
```

`RuntimeCapabilities`(기동 시간·메모리 오버헤드·격리 수준·네트워크 지원 여부 등)를 `RuntimePreference`(Security / Speed / Memory)와 맞춰 런타임을 고르는 것이 `RuntimeSelector`다.

**선택적 능력 인터페이스**: 모든 런타임이 제공할 수 없는 기능은 별도 인터페이스로 표현하고, 지원하는 런타임만 구현한다.

- `IResourceMonitor` — 자원 사용량 조회·위반 판정
- `IReconnectableRuntime` — 이미 살아 있는 환경에 다시 붙기. 컨테이너처럼 호스트 프로세스보다 오래 사는 환경만 구현한다(프로세스 기반 런타임은 원리적으로 불가능).

#### IExecutionEnvironment — 하나의 살아 있는 환경
```csharp
public interface IExecutionEnvironment : IAsyncDisposable
{
    string EnvironmentId { get; }              // 컨테이너 id 등, 환경 자신의 식별자
    RuntimeType RuntimeType { get; }
    EnvironmentState State { get; }

    Task<CommandResult> ExecuteAsync(Command command, CancellationToken ct = default);
    Task<EnvironmentState> GetStateAsync(CancellationToken ct = default);
    Task CleanupAsync(CancellationToken ct = default);
    Task<ResourceUsage?> GetResourceUsageAsync(CancellationToken ct = default);
}
```

`EnvironmentId`는 **환경 자신의 식별자**다 — Docker 런타임에서는 컨테이너 id 그대로이며, 세션 저장소에도 그 값이 실린다. 다른 호스트 인스턴스가 세션을 이어받을 때 이 값만으로 컨테이너에 재연결하므로, 합성 식별자를 쓰면 재연결·정리·조회가 모두 불가능해진다.

Docker 환경은 컨테이너를 `sleep infinity`로 띄워 두고 명령마다 `exec`한다 — 그래서 세션 안에서 파일시스템 상태가 유지된다. 컨테이너의 `HostConfig`는 `RuntimeConfig`의 `ResourceLimits`(메모리·CPU 상한)와 `PermissionSettings`(`AllowNet` → 네트워크 모드)에서 만들어진다.

---

## 데이터 모델

### Session
```csharp
public sealed class Session
{
    public string SessionId { get; set; }          // GUID
    public string EnvironmentId { get; set; }      // runtime-issued environment id
                                                   // (Docker: container id)
    public RuntimeType RuntimeType { get; set; }   // Docker, Deno, Bun, Node, ...
    public string Language { get; set; }           // python, javascript, go, csharp
    public DateTime CreatedAt { get; set; }
    public DateTime LastActivity { get; set; }
    public SessionState State { get; set; }
    public SessionConfig Config { get; set; }
    public Dictionary<string, object> Metadata { get; set; }
    public int ExecutionCount { get; set; }

    public bool IsExpired(DateTime now)
    {
        var idleTime = now - LastActivity;
        var lifetime = now - CreatedAt;
        return idleTime.TotalMinutes > Config.IdleTimeoutMinutes ||
               lifetime.TotalMinutes > Config.MaxLifetimeMinutes;
    }
}
```

### SessionConfig
```csharp
public sealed class SessionConfig
{
    public string Language { get; set; }
    public RuntimePreference? RuntimePreference { get; set; }  // 보안(기본값)/속도/메모리
    public RuntimeType? RuntimeType { get; set; }              // 지정하면 선택을 건너뛴다
    public string? DockerImage { get; set; }                   // DockerRuntimeOptions.AllowSessionImage 일 때만
    public int IdleTimeoutMinutes { get; set; } = 30;
    public int MaxLifetimeMinutes { get; set; } = 120;
    public long? MemoryLimitMB { get; set; }
    public long? CpuShares { get; set; }
    public int? CommandTimeoutSeconds { get; set; }            // null이면 호스트 런타임 5분, Docker 제한 없음
    public SecurityConfig Security { get; set; } = new();
}
```

### CommandResult
```csharp
public sealed class CommandResult
{
    public string? Id { get; set; }
    public bool Success { get; set; }
    public object? Result { get; set; }
    public string? Error { get; set; }
    public int DurationMs { get; set; }

    public static CommandResult Ok(object? result = null, int durationMs = 0);
    public static CommandResult Fail(string error, int durationMs = 0);
}
```

---

## 성능 최적화

### 1. 컨테이너 재사용 (Session)
```
Before (Stateless):
- Container create: ~200ms
- Code execution: 100-500ms
- Container cleanup: ~100ms
- Total: 400-800ms per execution

After (Session):
- First execution: ~400ms (create session)
- Subsequent: ~100-200ms (reuse container)
- Improvement: 50-75% faster
```

### 2. Shell 우회 (Command System)
```
Before (Shell-based):
Request → "/bin/sh -c 'command'" → Parse → Execute
- Shell overhead: ~20-50ms

After (Direct API):
Request → Docker API → Direct Execute
- No shell parsing
- Improvement: ~20% faster
```

### 3. 병렬 처리
- **세션 풀링**: `ConcurrentDictionary` 기반
- **명령 실행**: `SemaphoreSlim` 동시성 제어
- **자동 정리**: Background worker (1분 간격)

---

## 보안 아키텍처

### 1. Docker 격리
```csharp
var createParams = new CreateContainerParameters
{
    Image = dockerImage,
    Cmd = new[] { "sleep", "infinity" },
    HostConfig = new HostConfig
    {
        Memory = memoryLimitBytes,           // 세션의 memoryLimitMB, 없으면 DockerRuntimeOptions.DefaultMemoryLimitMB(2048)
        CPUShares = cpuShares,               // 세션의 cpuShares
        PidsLimit = 4096,                    // DockerRuntimeOptions.DefaultMaxProcesses
        CapDrop = ["ALL"],                   // DockerRuntimeOptions.KeepCapabilities
        SecurityOpt = ["no-new-privileges"],
        NetworkMode = allowNet ? "bridge" : "none", // 세션의 security.sandboxDisableNetwork
        AutoRemove = false               // 수동 관리
    }
};
```

### 2. 리소스 제한
- **메모리**: 세션의 `memoryLimitMB`. 정하지 않으면 Docker 세션은 2048MB(`DefaultMemoryLimitMB`), 호스트에서 도는 런타임은 제한이 없다
- **CPU**: 세션의 `cpuShares`. 정하지 않으면 제한이 없다
- **프로세스**: 기본 4096개
- **네트워크**: 패키지를 받을 수 있게 열려 있고, `security.sandboxDisableNetwork`가 끊는다
- **실행 시간**: `execute`의 `timeout`, 없으면(그리고 `shell`은 언제나) 세션의 `commandTimeoutSeconds`. 둘 다 없으면 호스트에서 도는 런타임은 5분, Docker 세션은 제한이 없다

### 3. 명령 검사 (`security`)

세션을 만들 때 준 `security` 설정은 그 세션의 모든 명령에 걸린다. `SessionManager`가 런타임이 연 환경을
`SecurityEnhancedEnvironment`로 감싸므로 거절된 명령은 런타임에 닿지 않고, 설정은 세션과 함께 저장돼 다른
서버 인스턴스가 세션을 이어받아도 그대로다. 설정마다의 뜻은 [사용 가이드](USAGE.md#security)에 있다.

이것은 격리가 아니다. 셸 명령은 런타임이 허락하는 모든 일을 할 수 있고 패턴은 쉽게 돌아갈 수 있다. 경계는
컨테이너이고, 이 검사는 그 안에서 실수와 폭주를 잡는다.

### 4. 세션 관리
- **IdleTimeout**: 30분 (기본)
- **MaxLifetime**: 120분 (기본)
- **자동 정리**: Background worker

---

## 확장성

### 수평 확장 (향후)
```
┌──────────────┐   ┌──────────────┐   ┌──────────────┐
│ API Server 1 │   │ API Server 2 │   │ API Server 3 │
└──────┬───────┘   └──────┬───────┘   └──────┬───────┘
       │                  │                  │
       └──────────────────┴──────────────────┘
                          │
                          ▼
                 ┌─────────────────┐
                 │ Redis (Sessions)│
                 └─────────────────┘
```

### 현재 제약사항
- **단일 인스턴스**: 세션이 메모리에 저장
- **로컬 Docker**: 단일 Docker 엔진

### 향후 개선
- [ ] Redis 기반 세션 스토리지
- [ ] 분산 Docker 오케스트레이션
- [ ] Kubernetes 배포
- [ ] 로드 밸런싱

---

## 모니터링 & 관리

### Health Check
```
GET http://localhost:5000/health
```

### 메트릭 (계획)
- 활성 세션 수
- 평균 실행 시간
- 에러율
- 컨테이너 리소스 사용량

### 로깅
- Serilog 통합 (Console + File)
- 구조화된 로그
- 에러 추적

---

## 참조 문서

- [사용자 가이드](USAGE.md)
