# CodeBeaker 사용 가이드

## 🚀 빠른 시작

### 1. Docker 이미지

Docker 런타임은 처음 쓸 때 자기 판과 함께 발행된 이미지(`ghcr.io/iyulab/codebeaker-<언어>:v<판>`, `linux/amd64`·`linux/arm64`)를 받는다. 따로 할 일은 없다. 다른 이미지를 쓰려면 `DockerRuntimeOptions`(API 서버에서는 구성의 `Docker` 절, 환경 변수로는 `Docker__ImageRegistry` 꼴)를 정한다.

| 설정 | 기본값 | 뜻 |
|---|---|---|
| `ImageRegistry` | `ghcr.io/iyulab` | 이미지를 받을 레지스트리(미러 등). 빈 문자열이면 Docker 호스트에 있는 이미지만 쓴다 |
| `ImageTag` | 이 판의 `v<판>` | 이미지 태그 |
| `AllowSessionImage` | `false` | 세션이 `dockerImage`로 자기 이미지를 지정하는 것을 허용할지 |

서버는 Docker 런타임만 내놓는다. Deno · Bun · Node.js · Python 런타임은 세션의 코드를 서버와 같은 호스트의 프로세스로 돌리며, `Runtimes:AllowHost`(환경 변수 `Runtimes__AllowHost=true`)를 켰을 때만 쓸 수 있다. 켠 뒤에도 세션은 가장 강하게 격리하는 런타임에서 열리고, 다른 것은 `runtimeType`이나 `runtimePreference`(`Speed` · `Memory`)로 청할 때만 쓴다.

이미지를 고치며 개발할 때는 소스에서 빌드한다. 개발 환경(`dotnet run`)의 API 서버는 `appsettings.Development.json`에 따라 이 이미지를 쓴다.

```powershell
# Windows
.\scripts\build-runtime-images.ps1

# Linux/Mac
./scripts/build-runtime-images.sh
```

### 2. API 서버 실행

**방법 1: 개발 환경**

```bash
# API 서버 실행 (WebSocket + JSON-RPC)
cd src/CodeBeaker.API
dotnet run
```

**방법 2: Docker Compose (프로덕션)**

```bash
docker-compose up -d
```

---

## 📡 WebSocket 연결

### 기본 URL
- Development: `ws://localhost:5000/ws/jsonrpc`
- Production: `ws://your-domain/ws/jsonrpc`

### WebSocket 클라이언트 예제

**JavaScript (브라우저)**:
```javascript
const ws = new WebSocket('ws://localhost:5000/ws/jsonrpc');

ws.onopen = () => {
  console.log('Connected to CodeBeaker');
};

ws.onmessage = (event) => {
  const response = JSON.parse(event.data);
  console.log('Response:', response);
};

ws.onerror = (error) => {
  console.error('WebSocket error:', error);
};

// JSON-RPC 요청 전송
function sendRequest(method, params, id = 1) {
  ws.send(JSON.stringify({
    jsonrpc: '2.0',
    id: id,
    method: method,
    params: params
  }));
}
```

**Node.js**:
```javascript
const WebSocket = require('ws');

const ws = new WebSocket('ws://localhost:5000/ws/jsonrpc');

ws.on('open', () => {
  // 세션 생성
  ws.send(JSON.stringify({
    jsonrpc: '2.0',
    id: 1,
    method: 'session.create',
    params: { language: 'python' }
  }));
});

ws.on('message', (data) => {
  const response = JSON.parse(data);
  console.log('Response:', response);
});
```

**Python**:
```python
import asyncio
import websockets
import json

async def codebeaker_client():
    uri = "ws://localhost:5000/ws/jsonrpc"
    async with websockets.connect(uri) as ws:
        # 세션 생성
        request = {
            "jsonrpc": "2.0",
            "id": 1,
            "method": "session.create",
            "params": {"language": "python"}
        }
        await ws.send(json.dumps(request))
        response = await ws.recv()
        print(json.loads(response))

asyncio.run(codebeaker_client())
```

---

## 🎯 세션 기반 실행 (권장)

세션 기반 실행은 컨테이너를 재사용하여 50-75% 성능 향상을 제공합니다.

### 1. 세션 생성

**요청**:
```json
{
  "jsonrpc": "2.0",
  "id": 1,
  "method": "session.create",
  "params": {
    "language": "python",
    "idleTimeoutMinutes": 30,
    "maxLifetimeMinutes": 120,
    "memoryLimitMB": 512
  }
}
```

**응답**:
```json
{
  "jsonrpc": "2.0",
  "id": 1,
  "result": {
    "sessionId": "abc123def456",
    "environmentId": "xyz789",
    "runtimeType": "Docker",
    "language": "python",
    "supportedCommands": ["write_file", "read_file", "shell", "execute", "…"],
    "createdAt": "2025-10-27T12:00:00Z",
    "state": "Active",
    "config": {
      "idleTimeoutMinutes": 30,
      "maxLifetimeMinutes": 120
    }
  }
}
```

`supportedCommands`는 이 세션이 받는 명령의 `type`이다. 런타임이 스스로 밝히는 것이라, 명령을 보내
보고 거절당하지 않아도 무엇을 쓸 수 있는지 안다.

요청에 없는 필드 이름을 쓰면 무시되지 않고 `-32602`로 거절되며, `data`가 그 이름을 말한다.

### 2. 파일 작성

**요청**:
```json
{
  "jsonrpc": "2.0",
  "id": 2,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123def456",
    "command": {
      "type": "write_file",
      "path": "/workspace/hello.py",
      "content": "print('Hello, World!')",
      "mode": "Create"
    }
  }
}
```

**응답**:
```json
{
  "jsonrpc": "2.0",
  "id": 2,
  "result": {
    "success": true,
    "result": {
      "path": "/workspace/hello.py",
      "bytes": 22
    },
    "error": null,
    "durationMs": 45
  }
}
```

### 3. 코드 실행

**요청**:
```json
{
  "jsonrpc": "2.0",
  "id": 3,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123def456",
    "command": {
      "type": "shell",
      "command": "python3",
      "args": ["/workspace/hello.py"],
      "workingDirectory": "/workspace"
    }
  }
}
```

**응답**:
```json
{
  "jsonrpc": "2.0",
  "id": 3,
  "result": {
    "success": true,
    "result": {
      "exitCode": 0,
      "stdout": "Hello, World!\n",
      "stderr": ""
    },
    "error": null,
    "durationMs": 125
  }
}
```

`shell` 명령의 결과는 어느 런타임(Docker, Python, Node, Deno, Bun, Native)에서 실행했든 같은 형태다.

- 명령이 끝까지 실행됐다면 `result` 는 항상 `{ exitCode, stdout, stderr }` 이다 — 종료 코드가 0 이 아니어도 마찬가지다.
- `success` 는 `exitCode == 0` 과 같다. 0 이 아닌 종료 코드로 끝난 명령은 `success: false` 다.
- `error` 는 성공이면 `null`, 실패면 그 명령의 stderr(끝의 줄바꿈 제외)다. stderr 가 비어 있으면
  종료 코드를 밝힌 메시지(`Command failed with exit code N`)가 온다. 성공한 명령이 stderr 에 쓴
  내용(경고 등)은 `error` 가 아니라 `result.stderr` 에만 있다.
- 명령이 끝나지 못했다면(시간 초과, 실행 파일을 찾지 못함 등) `result` 는 `null` 이고
  `success: false`, `error` 에 사유가 온다.

0 이 아닌 종료 코드로 끝난 경우(`ls /workspace/missing`):

```json
{
  "jsonrpc": "2.0",
  "id": 3,
  "result": {
    "success": false,
    "result": {
      "exitCode": 2,
      "stdout": "",
      "stderr": "ls: cannot access '/workspace/missing': No such file or directory\n"
    },
    "error": "ls: cannot access '/workspace/missing': No such file or directory",
    "durationMs": 48
  }
}
```

### 4. 파일 읽기

**요청**:
```json
{
  "jsonrpc": "2.0",
  "id": 4,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123def456",
    "command": {
      "type": "read_file",
      "path": "/workspace/hello.py"
    }
  }
}
```

**응답**:
```json
{
  "jsonrpc": "2.0",
  "id": 4,
  "result": {
    "success": true,
    "result": {
      "path": "/workspace/hello.py",
      "content": "print('Hello, World!')"
    },
    "error": null,
    "durationMs": 35
  }
}
```

### 5. 세션 목록 조회

**요청**:
```json
{
  "jsonrpc": "2.0",
  "id": 5,
  "method": "session.list",
  "params": {}
}
```

**응답**:
```json
{
  "jsonrpc": "2.0",
  "id": 5,
  "result": {
    "count": 1,
    "sessions": [
      {
        "sessionId": "abc123def456",
        "environmentId": "xyz789",
        "runtimeType": "Docker",
        "language": "python",
        "createdAt": "2025-10-27T12:00:00Z",
        "lastActivity": "2025-10-27T12:15:30Z",
        "state": "Idle",
        "executionCount": 3,
        "idleMinutes": 2.5,
        "lifetimeMinutes": 15.5
      }
    ]
  }
}
```

### 6. 세션 종료

**요청**:
```json
{
  "jsonrpc": "2.0",
  "id": 6,
  "method": "session.close",
  "params": {
    "sessionId": "abc123def456"
  }
}
```

**응답**:
```json
{
  "jsonrpc": "2.0",
  "id": 6,
  "result": {
    "sessionId": "abc123def456",
    "closed": true
  }
}
```

---

## 🔥 언어별 사용 예제

### Python 예제

```javascript
const ws = new WebSocket('ws://localhost:5000/ws/jsonrpc');

ws.onopen = async () => {
  // 1. 세션 생성
  ws.send(JSON.stringify({
    jsonrpc: '2.0',
    id: 1,
    method: 'session.create',
    params: { language: 'python' }
  }));
};

ws.onmessage = (event) => {
  const response = JSON.parse(event.data);

  if (response.id === 1) {
    // 세션 생성 완료
    const sessionId = response.result.sessionId;

    // 2. Python 코드 작성
    ws.send(JSON.stringify({
      jsonrpc: '2.0',
      id: 2,
      method: 'session.execute',
      params: {
        sessionId: sessionId,
        command: {
          type: 'write_file',
          path: '/workspace/script.py',
          content: 'for i in range(5):\n    print(f"Count: {i}")'
        }
      }
    }));
  } else if (response.id === 2) {
    // 파일 작성 완료, Python 실행
    const sessionId = 'abc123def456'; // 실제로는 저장된 값 사용

    ws.send(JSON.stringify({
      jsonrpc: '2.0',
      id: 3,
      method: 'session.execute',
      params: {
        sessionId: sessionId,
        command: {
          type: 'shell',
          command: 'python3',
          args: ['/workspace/script.py']
        }
      }
    }));
  } else if (response.id === 3) {
    // 실행 완료
    console.log('Output:', response.result.result.stdout);
    // Output: Count: 0\nCount: 1\nCount: 2\nCount: 3\nCount: 4\n
  }
};
```

### JavaScript (Node.js) 예제

```javascript
// 1. 세션 생성
{
  "jsonrpc": "2.0",
  "id": 1,
  "method": "session.create",
  "params": { "language": "javascript" }
}

// 2. JavaScript 코드 작성
{
  "jsonrpc": "2.0",
  "id": 2,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123",
    "command": {
      "type": "write_file",
      "path": "/workspace/app.js",
      "content": "const numbers = [1, 2, 3, 4, 5];\nconst sum = numbers.reduce((a, b) => a + b, 0);\nconsole.log(`Sum: ${sum}`);"
    }
  }
}

// 3. Node.js 실행
{
  "jsonrpc": "2.0",
  "id": 3,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123",
    "command": {
      "type": "shell",
      "command": "node",
      "args": ["/workspace/app.js"]
    }
  }
}
```

### Go 예제

```javascript
// 1. 세션 생성
{
  "jsonrpc": "2.0",
  "id": 1,
  "method": "session.create",
  "params": { "language": "go" }
}

// 2. Go 코드 작성
{
  "jsonrpc": "2.0",
  "id": 2,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123",
    "command": {
      "type": "write_file",
      "path": "/workspace/main.go",
      "content": "package main\n\nimport \"fmt\"\n\nfunc main() {\n    fmt.Println(\"Hello from Go\")\n}"
    }
  }
}

// 3. Go 실행
{
  "jsonrpc": "2.0",
  "id": 3,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123",
    "command": {
      "type": "shell",
      "command": "go",
      "args": ["run", "/workspace/main.go"]
    }
  }
}
```

### C# (.NET) 예제

```javascript
// 1. 세션 생성
{
  "jsonrpc": "2.0",
  "id": 1,
  "method": "session.create",
  "params": { "language": "csharp" }
}

// 2. C# 코드 작성
{
  "jsonrpc": "2.0",
  "id": 2,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123",
    "command": {
      "type": "write_file",
      "path": "/workspace/Program.cs",
      "content": "using System;\n\nclass Program\n{\n    static void Main()\n    {\n        Console.WriteLine(\"Hello from C#\");\n    }\n}"
    }
  }
}

// 3. C# 컴파일 및 실행
{
  "jsonrpc": "2.0",
  "id": 3,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123",
    "command": {
      "type": "shell",
      "command": "dotnet",
      "args": ["run", "-p:PublishAot=false", "--file", "/workspace/Program.cs"]
    }
  }
}
```

### Deno Runtime 예제 ⚡ NEW

**Deno는 JavaScript/TypeScript용 경량 런타임으로 25배 빠른 시작 속도를 제공합니다.** 서버가 `Runtimes:AllowHost`를 켰을 때 쓸 수 있고, 코드는 컨테이너가 아니라 서버의 호스트에서 돈다.

#### 기본 TypeScript 실행

```javascript
// 1. 세션 생성 (Deno 런타임)
{
  "jsonrpc": "2.0",
  "id": 1,
  "method": "session.create",
  "params": {
    "language": "deno",
    "idleTimeoutMinutes": 30
  }
}

// 2. TypeScript 코드 직접 실행 (ExecuteCodeCommand)
{
  "jsonrpc": "2.0",
  "id": 2,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123",
    "command": {
      "type": "execute",
      "code": "const greeting: string = 'Hello from Deno!';\nconsole.log(greeting);\nconst sum = (a: number, b: number): number => a + b;\nconsole.log(`Sum: ${sum(10, 20)}`);"
    }
  }
}

// 응답:
// {
//   "jsonrpc": "2.0",
//   "id": 2,
//   "result": {
//     "success": true,
//     "result": { "exitCode": 0, "stdout": "Hello from Deno!\nSum: 30\n", "stderr": "" },
//     "error": null,
//     "durationMs": 50
//   }
// }
```

#### 파일 기반 실행

```javascript
// 1. TypeScript 파일 작성
{
  "jsonrpc": "2.0",
  "id": 1,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123",
    "command": {
      "type": "write_file",
      "path": "calculator.ts",
      "content": "interface Calculator {\n  add(a: number, b: number): number;\n}\n\nconst calc: Calculator = {\n  add: (a, b) => a + b\n};\n\nconsole.log('Result:', calc.add(15, 25));"
    }
  }
}

// 2. Deno로 TypeScript 실행
{
  "jsonrpc": "2.0",
  "id": 2,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123",
    "command": {
      "type": "execute",
      "code": "// Import from file\nimport('./calculator.ts');"
    }
  }
}
```

#### 권한 제어 예제

```javascript
// 1. 제한된 권한으로 세션 생성
// 코드는 언제나 세션의 작업 공간만 읽고 쓰며, 환경 변수는 읽지 못한다.
{
  "jsonrpc": "2.0",
  "id": 1,
  "method": "session.create",
  "params": {
    "language": "deno",
    "security": {
      "sandboxDisableNetwork": true,        // 네트워크 차단
      "sandboxDisableShellCommands": true   // 다른 프로그램 실행 차단
    }
  }
}

// 2. 파일 읽기/쓰기 (허용됨)
{
  "jsonrpc": "2.0",
  "id": 2,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123",
    "command": {
      "type": "execute",
      "code": "await Deno.writeTextFile('data.txt', 'Hello!');\nconst content = await Deno.readTextFile('data.txt');\nconsole.log(content);"
    }
  }
}

// 3. 네트워크 접근 시도 (차단됨)
{
  "jsonrpc": "2.0",
  "id": 3,
  "method": "session.execute",
  "params": {
    "sessionId": "abc123",
    "command": {
      "type": "execute",
      "code": "const response = await fetch('https://api.github.com');"
    }
  }
}
// 응답: success 는 false, error 에 Deno 가 밝힌 거절 사유(api.github.com 네트워크 접근)가 온다
```

#### 성능 비교: Docker vs Deno

```javascript
// Docker Runtime (기존 방식)
// 세션 생성: ~2000ms
// 코드 실행: ~100ms
// 총 시간: ~2100ms

{
  "jsonrpc": "2.0",
  "id": 1,
  "method": "session.create",
  "params": { "language": "javascript" }  // Docker 사용
}

// Deno Runtime (경량 방식)
// 세션 생성: ~80ms
// 코드 실행: ~50ms
// 총 시간: ~130ms (25배 빠름!)

{
  "jsonrpc": "2.0",
  "id": 1,
  "method": "session.create",
  "params": { "language": "deno" }  // Deno 사용
}
```

#### AI 에이전트 시나리오

```javascript
// AI가 10번 연속 코드 실행 요청
for (let i = 0; i < 10; i++) {
  // Docker: ~3초 소요 (환경 생성 오버헤드)
  // Deno: ~1초 소요 (빠른 프로세스 시작)

  ws.send(JSON.stringify({
    jsonrpc: '2.0',
    id: i,
    method: 'session.create',
    params: { language: 'deno' }
  }));

  ws.send(JSON.stringify({
    jsonrpc: '2.0',
    id: i + 100,
    method: 'session.execute',
    params: {
      sessionId: sessionId,
      command: {
        type: 'execute',
        code: `console.log('Iteration ${i}');`
      }
    }
  }));
}

// 결과: 3배 빠른 응답 속도 🚀
```

#### Deno Runtime 장점

| 특징 | Docker Runtime | Deno Runtime |
|-----|---------------|--------------|
| 시작 시간 | 2000ms | **80ms** (25배 빠름) |
| 메모리 사용량 | 250MB | **30MB** (8배 적음) |
| TypeScript 지원 | 별도 컴파일 필요 | **네이티브 지원** |
| 격리 | **컨테이너** | 권한 (호스트의 프로세스) |
| 권한 제어 | 네트워크/파일 모두 격리 | **세밀한 권한 제어** |
| 추천 용도 | 복잡한 의존성 | **빠른 실행, AI 에이전트** |

---

## 📦 Command 타입 상세

### 1. WriteFileCommand

**파일 작성 또는 생성**

```json
{
  "type": "write_file",
  "path": "/workspace/file.txt",
  "content": "파일 내용",
  "mode": "Create"
}
```

**모드**:
- `Create`: 새 파일 생성 (기존 파일 덮어쓰기)
- `Append`: 기존 파일에 추가

**인코딩** (`encoding`, 생략하면 `Utf8`):
- `Utf8`: `content`를 텍스트로 쓴다
- `Base64`: `content`를 base64로 디코드한 바이트를 그대로 쓴다 — 아카이브 같은 바이너리 입력을 세션에 넣을 때. 올바른 base64가 아니면 아무것도 쓰지 않고 실패한다

```json
{
  "type": "write_file",
  "path": "/workspace/input.tar",
  "content": "dXN0YXIAMDA...",
  "encoding": "Base64"
}
```

없는 상위 디렉터리는 만들어진다. 샌드박스 사용자가 쓸 수 없는 경로면 명령이 실패한다.

### 2. ReadFileCommand

**파일 읽기**

```json
{
  "type": "read_file",
  "path": "/workspace/file.txt"
}
```

### 3. ExecuteShellCommand

**Shell 명령 실행**

```json
{
  "type": "shell",
  "command": "python3",
  "args": ["/workspace/script.py"],
  "workingDirectory": "/workspace"
}
```

### 4. CreateDirectoryCommand

**디렉토리 생성**

```json
{
  "type": "create_dir",
  "path": "/workspace/data"
}
```

### 5. CopyFileCommand

**파일 복사**

```json
{
  "type": "copy_file",
  "source": "/workspace/file1.txt",
  "destination": "/workspace/file2.txt"
}
```

### 6. ListFilesCommand

**디렉토리 목록 조회**

```json
{
  "type": "list_files",
  "path": "/workspace",
  "recursive": false,
  "pattern": "*.py"
}
```

### 7. ExecuteCodeCommand

**소스 코드 직접 실행** — 코드를 넘기면 세션의 언어로 실행한다. 파일을 만들어 둘 필요가 없다.

```json
{
  "type": "execute",
  "code": "print('hello')",
  "timeout": 30
}
```

`timeout`(초)을 생략하면 세션의 `commandTimeoutSeconds`를 따른다. 그것도 없으면 호스트에서 도는 런타임은 5분에 멈추고, Docker 세션에는 시간 제한이 없다. `shell`도 같다. 결과는 `shell`과 같은 `{ exitCode, stdout, stderr }`이다.

### 8. InstallPackagesCommand

**패키지 설치**

```json
{
  "type": "install_packages",
  "packages": ["requests", "numpy"]
}
```

세션의 언어가 쓰는 패키지 관리자(pip · npm · `go get` · `dotnet add package` 등)로 설치한다. `packages` 대신
`requirementsFile`에 작업 공간의 목록 파일(`requirements.txt`)을 줄 수도 있다. 결과는 `shell`과 같다.

### 9. DiffCommand

**두 파일 또는 두 문자열의 차이 생성**

```json
{
  "type": "diff",
  "originalPath": "/workspace/before.py",
  "modifiedPath": "/workspace/after.py"
}
```

### 10. ApplyPatchCommand

**패치 적용**

```json
{
  "type": "apply_patch",
  "patch": "--- a/file.py\n+++ b/file.py\n@@ -1 +1 @@\n-old\n+new\n",
  "targetPath": "/workspace/file.py"
}
```

`targetPath`는 패치할 **파일**이다(생략하면 패치 헤더의 파일명을 쓴다). 적용되지 않는 헝크가 있으면
명령이 실패하고, `result`에는 어느 헝크가 실패했는지 담긴 패치 결과가 그대로 실린다. 대상 파일이 없어도 실패한다.

### 11. StartServiceCommand

**세션 옆에 서비스 띄우기** (Docker 런타임)

```json
{
  "type": "start_service",
  "service": "postgres"
}
```

준비될 때까지 기다린 뒤 접속 방법을 돌려준다. 이미 띄운 이름이면 같은 답을 바로 준다.

```json
{ "host": "postgres", "connection": "Host=postgres;Username=postgres;Password=throwaway" }
```

무엇을 띄울 수 있는지는 호스트가 이름으로 정한다. 정하지 않으면 아무것도 띄울 수 없다.

```json
{
  "Docker": {
    "Services": {
      "postgres": {
        "Image": "postgres:17-alpine",
        "Environment": { "POSTGRES_PASSWORD": "throwaway" },
        "Connection": "Host=postgres;Username=postgres;Password=throwaway",
        "ReadyCommand": [ "pg_isready", "-h", "127.0.0.1" ]
      }
    }
  }
}
```

| 설정 | 기본값 | 뜻 |
|---|---|---|
| `Image` | (필수) | 띄울 이미지. 처음 쓸 때 받는다 |
| `Environment` | 없음 | 서비스 컨테이너의 환경 변수. 세션에는 보이지 않는다 |
| `Connection` | 없음 | 세션에 그대로 주는 접속 방법. 세션 안의 코드가 읽으므로 다른 곳에서 쓰지 않는 비밀번호만 넣는다 |
| `ReadyCommand` | 없음 | 서비스 컨테이너 안에서 성공하면 준비된 것으로 보는 명령. 없으면 컨테이너가 뜨는 즉시 준비된 것으로 본다 |
| `StartTimeout` | 2분 | 준비될 때까지 기다리는 시간(이미지를 받는 시간은 빼고) |
| `MemoryLimitMB` | 2048 | 서비스 컨테이너의 메모리. 세션의 한도에 들지 않는다 |

서비스는 그 세션만 닿는 네트워크에 놓인다. 그 네트워크에는 인터넷 · 호스트 · 다른 세션으로 나가는 길이 없다. 세션을 닫으면 함께 지워진다.

> **런타임마다 지원하는 타입이 다르다.** 지원하지 않는 조합은 거절되며, 모든 런타임이
> 처리하는 것은 `shell` 뿐이다. 조합표는 `ARCHITECTURE.md` 의 「Command 타입 시스템」 절에 있다.

---

## 🎬 실전 시나리오

### 시나리오 1: 멀티턴 대화 (파일시스템 상태 유지)

```javascript
// 1. 세션 생성
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 1,
  method: 'session.create',
  params: { language: 'python' }
}));

// 2. 첫 번째 코드 실행 (변수 정의)
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 2,
  method: 'session.execute',
  params: {
    sessionId: sessionId,
    command: {
      type: 'write_file',
      path: '/workspace/data.py',
      content: 'x = 10\ny = 20'
    }
  }
}));

// 3. 두 번째 코드 실행 (변수 사용)
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 3,
  method: 'session.execute',
  params: {
    sessionId: sessionId,
    command: {
      type: 'write_file',
      path: '/workspace/calc.py',
      content: 'from data import x, y\nprint(f"Sum: {x + y}")'
    }
  }
}));

// 4. 실행
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 4,
  method: 'session.execute',
  params: {
    sessionId: sessionId,
    command: {
      type: 'shell',
      command: 'python3',
      args: ['/workspace/calc.py']
    }
  }
}));
// Output: Sum: 30
```

### 시나리오 2: 패키지 설치 및 사용

```javascript
// 1. 세션 생성
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 1,
  method: 'session.create',
  params: { language: 'python' }
}));

// 2. pip 패키지 설치
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 2,
  method: 'session.execute',
  params: {
    sessionId: sessionId,
    command: {
      type: 'shell',
      command: 'pip',
      args: ['install', '--no-cache-dir', 'requests']
    }
  }
}));

// 3. 패키지 사용 코드 작성
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 3,
  method: 'session.execute',
  params: {
    sessionId: sessionId,
    command: {
      type: 'write_file',
      path: '/workspace/api_test.py',
      content: 'import requests\nprint("requests version:", requests.__version__)'
    }
  }
}));

// 4. 실행
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 4,
  method: 'session.execute',
  params: {
    sessionId: sessionId,
    command: {
      type: 'shell',
      command: 'python3',
      args: ['/workspace/api_test.py']
    }
  }
}));
```

### 시나리오 3: 데이터 파일 처리

```javascript
// 1. CSV 데이터 작성
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 1,
  method: 'session.execute',
  params: {
    sessionId: sessionId,
    command: {
      type: 'write_file',
      path: '/workspace/data.csv',
      content: 'name,age\nAlice,30\nBob,25\nCharlie,35'
    }
  }
}));

// 2. 데이터 처리 코드
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 2,
  method: 'session.execute',
  params: {
    sessionId: sessionId,
    command: {
      type: 'write_file',
      path: '/workspace/process.py',
      content: `
import csv

with open('/workspace/data.csv', 'r') as f:
    reader = csv.DictReader(f)
    total_age = sum(int(row['age']) for row in reader)

print(f"Total age: {total_age}")
`
    }
  }
}));

// 3. 실행
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 3,
  method: 'session.execute',
  params: {
    sessionId: sessionId,
    command: {
      type: 'shell',
      command: 'python3',
      args: ['/workspace/process.py']
    }
  }
}));

// 4. 결과 파일 읽기
ws.send(JSON.stringify({
  jsonrpc: '2.0',
  id: 4,
  method: 'session.execute',
  params: {
    sessionId: sessionId,
    command: {
      type: 'read_file',
      path: '/workspace/data.csv'
    }
  }
}));
```

---

## ⚙️ 세션 설정 옵션

### SessionConfig 파라미터

```json
{
  "language": "python",
  "idleTimeoutMinutes": 30,
  "maxLifetimeMinutes": 120,
  "memoryLimitMB": 512,
  "cpuShares": 1024
}
```

**파라미터 설명**:
- `language`: 언어 선택 (python, javascript, go, csharp)
- `idleTimeoutMinutes`: 유휴 타임아웃 (기본: 30분)
- `maxLifetimeMinutes`: 최대 생명 주기 (기본: 120분)
- `memoryLimitMB`: 메모리 제한 (기본: Docker 세션은 서버의 `Docker:DefaultMemoryLimitMB`인 2048, 호스트에서 도는 런타임은 없음)
- `cpuShares`: CPU 가중치 (기본: Docker 의 기본값)
- `commandTimeoutSeconds`: 명령 하나가 돌 수 있는 시간(초). 넘으면 멈추고 `Execution timeout`으로 실패한다 (기본: 호스트에서 도는 런타임은 300, Docker 세션은 제한 없음)
- `dockerImage`: 이 세션을 열 이미지 (선택 사항). 서버가 `AllowSessionImage`를 켰을 때만 쓸 수 있고, 꺼져 있으면 세션이 열리지 않는다. 세션은 Docker 런타임에서 열리며, 이미지는 컨테이너가 계속 돌 수 있게 `sleep`을 갖춰야 한다
- `security`: 이 세션의 명령에 거는 검사 (아래)

### security

```json
{
  "language": "python",
  "security": {
    "executionsPerMinute": 60,
    "maxExecutionsPerSession": 1000,
    "allowedFileExtensions": [".py", ".txt"],
    "blockedCommandPatterns": ["sudo\\s+"],
    "sandboxDisableNetwork": true
  }
}
```

| 설정 | 기본 | 뜻 |
|------|------|-----|
| `executionsPerMinute` | 없음 | 1분에 실행할 수 있는 명령 수 |
| `maxExecutionsPerSession` | 없음 | 세션이 끝날 때까지 실행할 수 있는 명령 수 |
| `maxCodeLength` | 없음 | `execute` 코드의 최대 글자 수 |
| `maxOutputLength` | 없음 | 결과에 싣는 출력의 최대 글자 수. 넘으면 잘리고, `read_file`은 거절된다 |
| `allowedFileExtensions` | 없음 | 명령이 이름 지을 수 있는 파일 확장자. 비어 있으면 모두 허용 |
| `blockedPathPatterns` | 없음 | 거절할 경로의 정규식 |
| `blockedCommandPatterns` | 없음 | 거절할 셸 명령 · 코드의 정규식 |
| `sandboxRestrictFilesystem` | `true` | 명령이 이름 짓는 경로를 작업 공간 안으로 제한 |
| `sandboxDisableNetwork` | `false` | 네트워크를 끊는다 (Docker · Deno) |
| `sandboxDisableShellCommands` | `false` | `shell` 명령을 거절한다 |
| `enableAuditLogging` | `false` | 명령과 거절을 서버 로그에 남긴다. 인자까지 그대로 남는다 |

정규식이 아닌 패턴을 주면 세션이 열리지 않는다. 이 검사는 실수와 폭주를 잡는 것이지 격리가 아니다 —
믿을 수 없는 코드는 Docker 런타임에서 실행한다.

---

## 🔍 에러 처리

### 에러 응답 형식

```json
{
  "jsonrpc": "2.0",
  "id": 1,
  "error": {
    "code": -32600,
    "message": "Invalid Request",
    "data": "Additional error details"
  }
}
```

### 일반적인 에러 코드

| 코드 | 의미 | 해결 방법 |
|------|------|-----------|
| -32600 | Invalid Request | JSON-RPC 형식 확인 |
| -32601 | Method not found | 메서드 이름 확인 (session.create, session.execute 등) |
| -32602 | Invalid params | 파라미터 형식 확인 |
| -32603 | Internal error | 서버 로그 확인 |

### 명령 실행 에러

```json
{
  "jsonrpc": "2.0",
  "id": 2,
  "result": {
    "success": false,
    "result": null,
    "error": "File not found: /workspace/missing.py",
    "durationMs": 15
  }
}
```

---

## 📊 성능 특성

### 세션 기반 vs 단일 실행

```
단일 실행 (Stateless):
- Container create: ~200ms
- Code execution: 100-500ms
- Container cleanup: ~100ms
- Total: ~400-800ms

세션 실행 (Stateful):
- First execution: ~400ms (세션 생성)
- Subsequent: ~100-200ms (컨테이너 재사용)
- Improvement: 50-75% faster
```

### 최적화 팁

1. **세션 재사용**: 여러 실행이 필요한 경우 세션을 유지하세요
2. **배치 명령**: 여러 명령을 순차적으로 실행하여 왕복 시간 절약
3. **메모리 관리**: `memoryLimitMB`로 필요한 만큼만 허용 (정하지 않으면 Docker 세션은 2GB)
4. **세션 정리**: 사용 완료 후 session.close로 명시적 종료

---

## 🔧 문제 해결

### WebSocket 연결 실패

1. API 서버 실행 확인:
```bash
curl http://localhost:5000/health
```

2. WebSocket 엔드포인트 확인:
```bash
wscat -c ws://localhost:5000/ws/jsonrpc
```

### 세션 생성 실패

1. Docker 이미지 확인:
```bash
docker images | grep codebeaker
```

2. Docker 서비스 상태:
```bash
docker ps
docker info
```

### 명령 실행 실패

1. 세션 상태 확인:
```json
{
  "jsonrpc": "2.0",
  "id": 1,
  "method": "session.list",
  "params": {}
}
```

2. 컨테이너 로그 확인:
```bash
docker logs <container-id>
```

### 세션 자동 종료

세션은 다음 조건에서 자동 종료됩니다:
- IdleTimeout (기본 30분) 동안 활동이 없는 경우
- MaxLifetime (기본 120분) 초과

세션 유지 방법:
- 주기적으로 명령 실행
- IdleTimeout 값 조정
- session.list로 세션 상태 모니터링

---

## 🛡️ 보안 고려사항

1. **컨테이너 격리**: Docker 세션은 capability 없이, 권한을 올릴 수 없는 독립된 컨테이너에서 실행. 다른 런타임은 서버와 같은 호스트의 프로세스이고, 서버가 `Runtimes:AllowHost`를 켜야 쓸 수 있다
2. **접속자 확인 없음**: 서버는 누가 붙는지 확인하지 않는다. 이 기계 밖에 내놓기 전에 인증하는 프록시를 앞에 둔다
3. **네트워크**: 패키지를 받을 수 있게 열려 있다. 필요 없으면 `security.sandboxDisableNetwork`로 끊는다
4. **리소스 제한**: Docker 세션의 프로세스 수와 메모리는 기본으로, CPU와 명령의 시간은 `cpuShares` · `commandTimeoutSeconds`를 정하면 제한된다
5. **자동 정리**: 유휴 세션 자동 종료로 리소스 관리
6. **경로 제한**: 파일 명령의 경로는 /workspace 안이어야 한다 (`security.sandboxRestrictFilesystem`)

---

## 📝 라이선스

MIT License - 자유롭게 사용, 수정, 배포 가능
