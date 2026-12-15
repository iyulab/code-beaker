# CodeBeaker

Multi-runtime code execution platform for .NET

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)](https://dotnet.microsoft.com/)
[![Docker](https://img.shields.io/badge/Docker-Runtime-2496ED)](https://www.docker.com/)
[![Deno](https://img.shields.io/badge/Deno-Runtime-black)](https://deno.land/)
[![Bun](https://img.shields.io/badge/Bun-Runtime-f9f1e1)](https://bun.sh/)
[![Node.js](https://img.shields.io/badge/Node.js-Runtime-339933)](https://nodejs.org/)
[![Python](https://img.shields.io/badge/Python-Runtime-3776AB)](https://www.python.org/)

## 개요

CodeBeaker는 다중 런타임을 지원하는 코드 실행 플랫폼입니다. WebSocket + JSON-RPC 2.0 프로토콜을 사용하여 실시간 양방향 통신을 제공하며, 세션 기반 실행 환경 재사용을 통해 성능을 향상시킵니다.

## 주요 기능

- **다중 런타임 지원**: Docker, Deno, Bun, Node.js, Python 5개 런타임
- **세션 관리**: 환경 재사용을 통한 성능 향상
- **패키지 관리**: npm, pip 자동 설치 지원
- **보안 기능**: 입력 검증, 속도 제한, 감사 로깅
- **실시간 통신**: WebSocket + JSON-RPC 2.0
- **모니터링**: Prometheus 메트릭, 헬스체크

## 지원 언어 및 런타임

| 언어       | 런타임    | 시작 시간 | 메모리 | 격리 수준 | 패키지 관리 |
|-----------|----------|---------|--------|---------|-----------|
| Python    | Docker   | ~560ms  | 250MB  | 9/10    | pip       |
| Python    | Native   | ~100ms  | 50MB   | 6/10    | pip+venv  |
| JavaScript| Bun      | ~50ms   | 25MB   | 7/10    | npm       |
| TypeScript| Bun      | ~50ms   | 25MB   | 7/10    | npm       |
| JavaScript| Deno     | ~80ms   | 30MB   | 7/10    | -         |
| TypeScript| Deno     | ~80ms   | 30MB   | 7/10    | -         |
| JavaScript| Node.js  | ~200ms  | 60MB   | 6/10    | npm       |
| JavaScript| Docker   | ~560ms  | 250MB  | 9/10    | npm       |

---

## 설치 및 실행

### 요구사항

- .NET 11 SDK and the .NET 10 runtime
- Docker Desktop (선택사항, Docker 런타임 사용 시)
- Node.js 18+ (선택사항, Node.js 런타임 사용 시)
- Python 3.9+ (선택사항, Python 런타임 사용 시)
- Deno 1.40+ (선택사항, Deno 런타임 사용 시)
- Bun 1.0+ (선택사항, Bun 런타임 사용 시)

### 시작하기

**Windows:**
```powershell
# Clone repository
git clone https://github.com/iyulab/code-beaker.git
cd codebeaker

# Build and run
dotnet build
dotnet run --project src/CodeBeaker.API
```

**Linux/Mac:**
```bash
# Clone repository
git clone https://github.com/iyulab/code-beaker.git
cd codebeaker

# Build and run
dotnet build
dotnet run --project src/CodeBeaker.API
```

### WebSocket 연결

```
ws://localhost:5039/ws/jsonrpc
```

### 사용 예제

```javascript
const ws = new WebSocket('ws://localhost:5039/ws/jsonrpc');

// 1. Create session with security
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 1,
  method: 'session.create',
  params: {
    language: 'javascript',
    runtimePreference: 'Speed',  // Speed, Security, Memory, Balanced
    security: {
      enableInputValidation: true,
      enableRateLimiting: true,
      executionsPerMinute: 60
    }
  }
}));

// 2. Install packages (npm/pip)
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 2,
  method: 'session.execute',
  params: {
    sessionId: 'abc123',
    command: {
      type: 'install_packages',
      packages: ['express', 'lodash']
    }
  }
}));

// 3. Execute code
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 3,
  method: 'session.execute',
  params: {
    sessionId: 'abc123',
    command: {
      type: 'execute',
      code: 'console.log("Hello from CodeBeaker!");'
    }
  }
}));
```

---

## 아키텍처

### 시스템 구조

```
┌──────────────────────────────────────────────┐
│         WebSocket Client (JSON-RPC 2.0)      │
└───────────────────┬──────────────────────────┘
                    │
                    ▼
┌──────────────────────────────────────────────┐
│            CodeBeaker API Server             │
│         (ASP.NET Core 8 + WebSocket)         │
│                                              │
│  ┌────────────────────────────────────────┐ │
│  │       SecurityEnhancedEnvironment      │ │
│  │  1. Rate Limiting                      │ │
│  │  2. Input Validation                   │ │
│  │  3. Command Execution                  │ │
│  │  4. Output Sanitization                │ │
│  │  5. Audit Logging                      │ │
│  └────────────────────────────────────────┘ │
│                                              │
│  ┌────────────────────────────────────────┐ │
│  │         Session Manager                │ │
│  │  - Runtime selection                   │ │
│  │  - Package management                  │ │
│  │  - Filesystem persistence              │ │
│  │  - Auto cleanup                        │ │
│  └────────────────────────────────────────┘ │
└───────────────────┬──────────────────────────┘
                    │
                    ▼
┌──────────────────────────────────────────────┐
│           Multi-Runtime Layer                │
│  ┌────────────────────────────────────────┐ │
│  │ Docker (Isolation: 9/10)               │ │
│  │ Startup: ~560ms | Memory: 250MB        │ │
│  └────────────────────────────────────────┘ │
│  ┌────────────────────────────────────────┐ │
│  │ Bun (Isolation: 7/10)                  │ │
│  │ Startup: ~50ms | Memory: 25MB          │ │
│  └────────────────────────────────────────┘ │
│  ┌────────────────────────────────────────┐ │
│  │ Deno (Isolation: 7/10)                 │ │
│  │ Startup: ~80ms | Memory: 30MB          │ │
│  └────────────────────────────────────────┘ │
│  ┌────────────────────────────────────────┐ │
│  │ Node.js (Isolation: 5/10)              │ │
│  │ Startup: ~100ms | Memory: 40MB         │ │
│  │ Package: npm (local/global)            │ │
│  └────────────────────────────────────────┘ │
│  ┌────────────────────────────────────────┐ │
│  │ Python (Isolation: 5/10)               │ │
│  │ Startup: ~200ms | Memory: 50MB         │ │
│  │ Package: pip (venv auto-created)       │ │
│  └────────────────────────────────────────┘ │
└──────────────────────────────────────────────┘
```

---

## 주요 기능

### 1. 다중 런타임 아키텍처

런타임 선택 전략에 따라 최적의 실행 환경을 자동으로 선택합니다.

```csharp
var selector = new RuntimeSelector(runtimes);

// 속도 우선
var runtime = await selector.SelectBestRuntimeAsync(
    "javascript", RuntimePreference.Speed);

// 보안 우선
var runtime = await selector.SelectBestRuntimeAsync(
    "python", RuntimePreference.Security);
```

### 2. 패키지 관리

**npm 패키지 설치**
```json
{
  "jsonrpc": "2.0",
  "method": "session.execute",
  "params": {
    "sessionId": "abc123",
    "command": {
      "type": "install_packages",
      "packages": ["express", "lodash", "@types/node"],
      "global": false
    }
  }
}
```

**pip 패키지 설치 (venv 자동 생성)**
```json
{
  "jsonrpc": "2.0",
  "method": "session.execute",
  "params": {
    "sessionId": "python-session",
    "command": {
      "type": "install_packages",
      "packages": ["requests", "numpy", "pandas"],
      "requirementsFile": "requirements.txt"
    }
  }
}
```

**기능**:
- npm: 로컬/전역 설치, package.json 지원
- pip: 자동 venv 생성, requirements.txt 지원, 세션 격리

### 3. 보안 기능

**5단계 보안 아키텍처**

```csharp
// Production security configuration
var security = new SecurityConfig
{
    // Layer 1: Input Validation
    EnableInputValidation = true,
    MaxCodeLength = 100_000,
    MaxOutputLength = 1_000_000,

    // Layer 2: Rate Limiting
    EnableRateLimiting = true,
    ExecutionsPerMinute = 60,
    MaxExecutionsPerSession = 1000,

    // Layer 3: Sandbox
    EnableSandbox = true,
    SandboxRestrictFilesystem = true,
    AllowedFileExtensions = new[] { ".js", ".py", ".txt", ".json" },

    // Layer 4: Audit Logging
    EnableAuditLogging = true,
    AuditLogRetentionDays = 90,

    // Layer 5: Pattern Blocking
    BlockedCommandPatterns = new[] { "rm -rf /", "sudo", "dd if=" }
};
```

**보안 기능**:
- 입력 검증: 코드/파일/명령어 검증 및 패턴 차단
- 속도 제한: 세션당 실행 제한 (기본 60회/분)
- 감사 로깅: 모든 작업 로그 기록 (12개 이벤트 타입)
- 샌드박스: 작업 공간 제한, 파일 확장자 필터링
- 공격 방어: 98.1% 탐지율 (147개 테스트 중 144개 통과)

**방어 대상**:
- 디렉토리 탐색 (100% 차단)
- 명령어 주입 (100% 차단)
- 패키지 주입 (100% 차단)
- 권한 상승 (100% 차단)
- DoS 공격 (속도 제한 + 리소스 제한)

### 4. 모니터링

**Prometheus 메트릭**
```
GET /metrics

# Application metrics
codebeaker_executions_total
codebeaker_execution_duration_seconds
codebeaker_active_sessions
codebeaker_security_violations_total
codebeaker_rate_limit_exceeded_total
```

**Health Checks**
```
GET /health          # Overall health
GET /health/ready    # Readiness
GET /health/live     # Liveness
```

**Documentation Site**
- Docusaurus-powered documentation
- API reference
- Architecture guides
- Production deployment guide

---

## 🧪 Testing

### Test Strategy

CodeBeaker separates tests into two categories:

**Unit Tests (CI + Local)**
- ✅ Run automatically on every push/PR
- Fast execution (~1-2 minutes)
- No external dependencies required
- Cover the core, runtimes, and command layers

**Integration Tests (CI + Local)**
- ⚠️ Require Docker and the runtime images
- Longer execution time (~2-5 minutes)
- Run in CI on every push/PR, in a job that builds the runtime images first
  and fails if any integration test is skipped
- End-to-end scenarios against a live daemon

### Test Results

```
Total: 288 passed, 0 failed, 9 skipped

Unit        199 passed (Core 114 · Runtimes 45 · Commands 40)
Integration  89 passed
Skipped       9 — Deno and Bun runtime tests, skipped when those
                  runtimes are not installed on the machine
```

### Run Tests

```bash
# CI Tests (Unit Tests - Fast)
dotnet test tests/CodeBeaker.Core.Tests
dotnet test tests/CodeBeaker.Commands.Tests
dotnet test tests/CodeBeaker.Runtimes.Tests

# Local Tests (Integration Tests - Requires Docker)
dotnet test tests/CodeBeaker.Integration.Tests

# All tests (Local Development)
dotnet test

# Security tests only
dotnet test --filter "FullyQualifiedName~Security"
```

### GitHub Actions Integration Tests

The CI workflow's `integration-tests` job runs the integration suite on pushes and pull requests to `main` and `develop`: it builds the four runtime images first and fails if a test skips instead of running. `scripts/run-all-tests.ps1` runs the same suites locally (`-SkipIntegration` without Docker).

## 성능

### 런타임 비교 (벤치마크 결과)

| 지표 | Docker | Bun | Deno | Node.js | Python |
|------|--------|-----|------|---------|--------|
| 시작 시간 | 560ms | 50ms | 80ms | 100ms | 200ms |
| 메모리 | 250MB | 25MB | 30MB | 40MB | 50MB |
| 코드 실행 | 1.2ms | <1ms | <1ms | <1ms | <2ms |
| 파일 작업 | 146ms | <5ms | <5ms | <5ms | <5ms |
| 격리 수준 | 9/10 | 7/10 | 7/10 | 5/10 | 5/10 |

**성능 특징**:
- Bun: Docker 대비 시작 시간 11배, 파일 작업 30배 빠름
- Deno: Docker 대비 시작 시간 7배, 파일 작업 30배 빠름
- Node.js: Docker 대비 시작 시간 5.6배, npm 생태계 지원
- Python: venv 격리, 최소 오버헤드
- 보안 오버헤드: <1% (실행당 3-10ms)

## 문서

### 핵심 문서
- [사용자 가이드](docs/USAGE.md) - WebSocket API 사용법
- [아키텍처](docs/ARCHITECTURE.md) - 시스템 설계
- [변경 사항](CHANGELOG.md) - 릴리스별 변경 사항(깨는 변경 포함)
- [릴리스 절차](docs/RELEASING.md) - 버전 상승 → 태그 push → nuget.org·GHCR·GitHub Release 자동 게시
- [문서 인덱스](DOCUMENTATION_INDEX.md) - 전체 문서 목록

### API 문서
- [문서 사이트 소스](docs-site/) — `docs/`의 내용을 정적 사이트로 빌드해 GitHub Pages에 배포한다

## 사용 사례

- **AI 에이전트**: LLM 생성 코드 안전 실행
- **코딩 플랫폼**: 온라인 저지, 코드 채점
- **CI/CD**: 빌드 및 테스트 자동화
- **교육**: 학생 코드 실행 및 피드백
- **대화형 노트북**: Jupyter 스타일 실행

## 🤖 AI Agent Sample (Phase 12)

CodeBeaker를 AI 에이전트가 활용하는 실전 샘플을 제공합니다.

### 기능
- **AI 코드 생성**: OpenAI API로 요구사항에 맞는 코드 자동 생성
- **자동 실행**: 생성된 코드를 CodeBeaker에서 안전하게 실행
- **결과 검증**: 실행 결과 확인 및 성공/실패 판단
- **점진적 개선**: 에러 발생 시 AI가 분석하고 수정 (향후 구현)

### 빠른 시작

```bash
# 1. .env 파일 설정 (프로젝트 루트)
echo "OPENAI_API_KEY=your-key-here" > .env
echo "OPENAI_MODEL=gpt-4" >> .env

# 2. CodeBeaker API 실행 (터미널 1)
dotnet run --project src/CodeBeaker.API

# 3. AI Agent 샘플 실행 (터미널 2)
cd samples/CodeBeaker.AI.Agent
dotnet run
```

### 실행 예시

```
[Scenario] Simple Coding: Write a Python function to calculate factorial...

[Step 1] Creating CodeBeaker session...
✅ Session created: session-abc123

[Step 2] Requesting code from OpenAI...
✅ Code generated

[Step 3] Writing code to CodeBeaker workspace...
✅ File written: solution.py

[Step 4] Executing code...
✅ Execution successful!

--- Output ---
120
3628800
--- End Output ---

✅ Scenario completed successfully!
```

### 문서
- [AI Agent 샘플 README](samples/CodeBeaker.AI.Agent/README.md)
- [사용자 가이드](docs/USAGE.md)

## 개발

### Project Structure

```
CodeBeaker/
├── src/
│   ├── CodeBeaker.Commands/      # Command type system
│   ├── CodeBeaker.Core/          # Core library
│   │   ├── Runtime/              # RuntimeSelector
│   │   ├── Sessions/             # SessionManager
│   │   └── Security/             # Security services (NEW)
│   ├── CodeBeaker.Runtimes/      # Runtime implementations
│   │   ├── Docker/
│   │   ├── Deno/
│   │   ├── Bun/
│   │   ├── Node/                 # Node.js runtime (NEW)
│   │   └── Python/               # Python runtime (NEW)
│   ├── CodeBeaker.JsonRpc/       # JSON-RPC router
│   └── CodeBeaker.API/           # WebSocket API
├── tests/
│   ├── CodeBeaker.Core.Tests/        # Unit tests
│   ├── CodeBeaker.Commands.Tests/    # Unit tests
│   ├── CodeBeaker.Runtimes.Tests/    # Unit tests
│   └── CodeBeaker.Integration.Tests/ # Integration tests (Docker required)
├── docs/                          # Core documentation
└── docs-site/                     # Documentation site source
```

### Build & Run

```bash
# Build solution
dotnet build

# Run API server
dotnet run --project src/CodeBeaker.API

# Run tests
dotnet test

# Run specific test category
dotnet test --filter "FullyQualifiedName~Security"

# Build documentation site
cd docs-site && npm start
```

## 로드맵

CodeBeaker는 `0.x` 단계다. 공개 계약은 아직 굳지 않았고, 더 나은 설계가 나오면
마이너 버전에서 바꾼다.

### 이미 있는 것
- 다중 런타임 아키텍처 (Docker, Deno, Bun, Node.js, Python)
- 세션 기반 실행 환경 재사용, 다른 인스턴스에서의 세션 재연결
- 패키지 관리 (npm, pip)
- 보안 계층 (입력 검증, 속도 제한, 감사 로깅, 리소스 상한)
- 모니터링 (Prometheus 메트릭, 헬스체크)

### 다음
- 감사 로그 영속성
- 사용자 기반·계층형 속도 제한
- 다중 노드 분산 실행
- 추가 런타임 (Ruby, Rust, Go)

## 기여

기여를 환영합니다:

1. Fork the repository
2. Create a feature branch
3. Commit your changes
4. Push to the branch
5. Open a Pull Request

## 라이선스

MIT License - [LICENSE](LICENSE) 파일 참조

## 참고

다음 프로젝트에서 영감을 받았습니다:
- [Judge0](https://github.com/judge0/judge0)
- [Piston](https://github.com/engineer-man/piston)
- [E2B](https://e2b.dev/)
- [Deno](https://deno.land/)
- [Bun](https://bun.sh/)
