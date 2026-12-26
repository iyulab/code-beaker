# Changelog

All notable changes to this project are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

CodeBeaker is in its `0.x` line: the public contract is not frozen yet, and a
better design is adopted rather than deferred. Breaking changes therefore appear
in minor releases, and this file is where a consumer finds out about them.

## [Unreleased]

### Added

- `commandTimeoutSeconds` in a session's settings: how long one command may run, on every runtime.
  `execute`'s own `timeout` goes before it. Unset, runtimes on the host still stop a command after
  five minutes and a Docker session lets it run.

### Changed

- **A Docker session that sets no `memoryLimitMB` gets 2048 MB.** It had no limit, so one session
  could take all the memory of the Docker host. `DockerRuntimeOptions.DefaultMemoryLimitMB`
  (`Docker:DefaultMemoryLimitMB` in the API server) changes the default; null removes it. An environment
  created without any `ResourceLimits` gets the same, instead of 512 MB.

## [0.7.0]

### Changed

- **A session that states no preference gets the most isolated runtime registered for its
  language, and is refused when that runtime is not available.** The default weighed start-up
  time and memory so heavily that Python or Node.js on the host won over Docker, and
  `RuntimePreference.Security` went down to the host when Docker was not running. A weaker
  runtime is used only when the session asks for it: `runtimeType`, or `runtimePreference`
  `Speed` or `Memory`.
- **The API server offers Docker only.** Deno, Bun, Node.js and Python run a session's code as
  processes of the server's host, and whoever reached the server could choose them. Set
  `Runtimes:AllowHost` (`Runtimes__AllowHost=true`) to offer them. The `deno` and `bun` languages
  need it.
- `RuntimeCapabilities.Isolation` (`None`, `Permissions`, `Container`) replaces `IsolationLevel`,
  a score out of ten that nothing measured. Bun has no permission model and says `None`.

### Removed

- `RuntimePreference.Balanced`. Leave the preference out, or name what matters.

## [0.6.0]

### Added

- The `codebeaker-dotnet` image carries Node.js 24 with npm, and pnpm and yarn through
  corepack: a .NET project with a web front end calls them while it builds.
- **`execute` and `install_packages` work in a Docker session.** Code runs in the
  session's language (Python, JavaScript or TypeScript, Go, C#) and packages are
  installed with pip, npm, `go get` or `dotnet add package`.
- **Every runtime takes the file commands** — `write_file`, `read_file`, `create_dir`,
  `copy_file`, `list_files`, `diff` and `apply_patch`. Node.js and Python sessions took
  none of them, Deno and Bun three.
- **A tar archive can be unpacked into a session**: `ISessionManager.ImportArchiveAsync` streams
  a checkout or a data set in, on every runtime, without holding it in memory as `write_file`
  does. .NET API only.
- A session says which commands it takes: `supportedCommands` in the `session.create`
  response, `Session.SupportedCommands` and `RuntimeCapabilities.SupportedCommands`. An
  unsupported command's error names the ones that are.

### Changed

- **`execute` and `install_packages` return what `shell` does**: `{exitCode, stdout, stderr}`
  instead of standard output as a string, with `error` null on success. `read_file` and
  `write_file` return `{path, content}` and `{path, bytes}` on every runtime; Deno and Bun
  returned strings. In .NET these are `ShellCommandOutput`, `ReadFileOutput`,
  `WriteFileOutput` and `ListFilesOutput`.
- **`execute`'s `timeout` is honoured**, on every runtime. Unset, runtimes on the host stop after
  five minutes and a Docker session does not. Its `packages`, `memoryLimit` and `cpuLimit` were
  never read and are gone: install packages with `install_packages`, and set limits on the session.
- **Shell commands on Deno and Bun run the program they name.** `deno x` was turned into
  `deno run x`, and Bun took the program's name for a script in the workspace.
- A Python session's shell commands use the session's virtual environment, and a session's
  environment variables reach shell commands on every runtime that runs on the host.
- Deno code may read and write the session's workspace only, no longer the host's `/tmp`,
  where other sessions' workspaces are.
- The environment classes behind the runtimes (`DenoEnvironment`, `NodeEnvironment`, …) are
  internal; a session is opened through its runtime.
- **A Docker session's container has no Linux capabilities, cannot gain privileges
  and may have at most 4096 processes and threads.** The published images run as an
  ordinary user and are not affected. In a session image that runs as root
  (`AllowSessionImage`), package managers such as `apt-get` stop working, and so does
  writing files that another user owns. A host that needs them sets
  `DockerRuntimeOptions.KeepCapabilities`, `AllowPrivilegeEscalation` or
  `DefaultMaxProcesses` (`Docker:…` in the API server); a session's own
  `ResourceLimits.MaxProcesses` still wins over the default.
- **Every field of a command and its result is named in camelCase**: `originalPath`,
  `modifiedPath`, `requirementsFile` and the others that were snake_case.
- **A field that no command or session has is refused** (`-32602`) instead of ignored, so
  a misspelt limit no longer passes for one that is set. Whatever else is wrong with the
  parameters is answered with the same code instead of an internal error.
- An internal error of the API server no longer sends its stack trace to the client.
- **The `security` settings of a session are in force.** Apart from the sandbox switches the
  runtimes read, they were accepted and did nothing: no pattern was matched, no rate counted
  and no output cut. Now every command passes them, on whichever instance the session
  runs. Because they bind, the defaults hold back no ordinary work: patterns, file
  extensions and limits are empty until set, and the audit log is off, since its
  entries hold commands with their arguments. `SecurityConfig.DestructiveCommandPatterns` is a starting
  list for `blockedCommandPatterns`. A pattern that is not a regular expression refuses the
  session.
- `executionsPerMinute`, `maxExecutionsPerSession`, `maxCodeLength` and `maxOutputLength` are
  nullable, and null, the default, sets no limit. A file longer than `maxOutputLength` is
  refused instead of cut.
- `docker-compose.yml` starts the API server: the Dockerfile it named was missing. It
  publishes the port on `127.0.0.1` only, because the server has no authentication of
  its own and holds the Docker socket.
- **`RedisSessionStore` no longer closes the connection it was given**, and is no
  longer `IAsyncDisposable`. Whoever creates the multiplexer disposes it, so it can be
  shared.

### Fixed

- **Output of a Docker session longer than 4 KB lost characters outside ASCII** where a piece of
  the stream ended inside one: Korean, Japanese or emoji text came back with replacement
  characters in it, from `shell`, `execute` and `read_file` alike. So did a request to the API
  server longer than that.
- `list_files` with a `pattern` left out every match that was not at the top, and failed in
  images whose `find` is not GNU's, such as the Go one.
- `apply_patch` reported success without writing when the patch removed the file's whole
  content, and `diff` refused empty content.
- Path validation read a relative path from the server's own directory instead of the
  session's workspace, took a directory beside the workspace for a part of it when their
  names began alike, and did not look at `list_files`, `diff` and `apply_patch`.
- With Redis as the session store, listing sessions failed while a session was being
  created: the lock of that creation was read as a session. Expired sessions were not
  cleaned up and memory limits not enforced in such a moment.

### Removed

- The Helm chart and the Kubernetes manifests. They deployed a worker that no longer
  exists and images that were never published.
- Settings that nothing read: `persistFilesystem` of a session and
  `enableInputValidation`, `enableRateLimiting`, `maxConcurrentSessions`, `enableSandbox`
  and `auditLogRetentionDays` of its `security`.

## [0.5.0]

### Added

- **A session can start a service next to it**, such as the database its code
  needs: the `start_service` command (`StartServiceCommand`) starts it, waits until
  it is ready and returns how to connect (`StartedService`). The host decides what
  is offered, by name, in `DockerRuntimeOptions.Services` (`Docker:Services` in the
  API server); nothing is offered by default. Services share a network with their
  session that has no route to the internet, the host or other sessions, and are
  removed with the session. Docker runtime only.

### Changed

- **Closing a Docker session takes no grace period any more** — its container is
  killed at once instead of after five seconds.
- **`SessionManager` is no longer `IDisposable`.** It held a Docker client of its
  own to close Docker sessions; now the runtime that opened a session closes it.
- **The C# image is built on the .NET 11 SDK** and carries the .NET 10 runtime and
  reference packs beside it, so projects targeting `net11.0` build and `net10.0`
  projects still run on .NET 10. The C# entry of `language.list` and
  `GET /api/language` reports `11.0`. The image no longer contains the .NET 10
  SDK: a repository whose `global.json` pins it without rolling forward to a newer
  major needs its own image (`DockerRuntimeOptions.ImageRegistry`).

## [0.4.0]

### Changed

- **The Docker runtime uses the images published with its own version**
  (`ghcr.io/iyulab/codebeaker-<language>:v<version>`) and pulls them on first
  use. It used to look for `codebeaker-<language>:latest` on the Docker host, so
  a machine that had only installed the package could not open a session. To keep
  using images built with `scripts/build-runtime-images`, pass
  `new DockerRuntimeOptions { ImageRegistry = "", ImageTag = "latest" }` to
  `DockerRuntime`; the API server reads the same settings from its `Docker`
  configuration section.
- **The `CODEBEAKER_IMAGE_REGISTRY` environment variable is gone.** Set
  `DockerRuntimeOptions.ImageRegistry` instead (`Docker__ImageRegistry` for the
  API server).
- **`LanguageDescriptor.DockerImage` is now `ImageName`**, without a registry or
  a tag. `DockerRuntimeOptions.ImageFor` gives the full reference, and
  `language.list` / `GET /api/language` report that reference as `dockerImage`.

### Added

- The runtime images are published for `linux/arm64` as well as `linux/amd64`.
- `DockerRuntimeOptions`: the registry, the tag, and whether a session may name
  its own image.

### Fixed

- **A session's `dockerImage` was ignored**: the session opened on the language's
  default image, or on another runtime, without saying so. It now opens on the
  image it names when the host sets `DockerRuntimeOptions.AllowSessionImage`, and
  is refused otherwise. Naming an image together with a runtime other than Docker
  is refused.
- An image that cannot be pulled now fails with the reason and the setting to
  change, instead of a later "no such image" from container creation. References
  with a registry port or a digest are pulled correctly.

## [0.3.0]

### Changed

- **Dependencies moved to their current releases**: `StackExchange.Redis` 3.5.0,
  `Docker.DotNet.Enhanced` 4.6.0 and `Microsoft.Extensions.Hosting.Abstractions`
  10.0.16 (all reach a consumer transitively).
- **All packages now target `net10.0`** (previously `net8.0`). .NET 8 leaves
  support in November 2026, and the framework-following dependencies
  (`Microsoft.Extensions.Hosting.Abstractions`, `Serilog.AspNetCore`) move to
  their 10.x lines with it. A consumer on `net8.0` or `net9.0` can no longer
  reference `CodeBeaker.Core`, `CodeBeaker.Commands`, or `CodeBeaker.Runtimes`
  without retargeting; nothing else in the public API changes for this reason.
- **The C# sandbox image moves to .NET 10** (`mcr.microsoft.com/dotnet/sdk:8.0`
  → `sdk:10.0`), and the C# entry of `language.list` / `GET /api/language` now
  reports `10.0` instead of `8.0`. This image is published for anyone to pull,
  so leaving it on .NET 8 past November 2026 would mean shipping an unpatched
  runtime. The image sets `DOTNET_ROLL_FORWARD=Major`, so user code targeting
  an older generation (`net8.0`, `net9.0`) still launches on the 10.0 runtime
  instead of failing to find its own — without that setting it does fail, which
  was verified in the built image. Two consequences are worth knowing: a
  sandbox runs with networking disabled unless the caller allows it, and only
  the SDK's own generation restores offline — a project pinned to `net8.0`
  needs network access to build, because its reference pack is not in the
  image. The sandbox account is unchanged (`coderunner`, UID 1000): the
  Ubuntu-based .NET 10 image ships a stock account at that UID, and the image
  now removes it so the UID stays the same across all four runtime images and
  matches the Helm `runAsUser`.
- **The Python, Node.js, and Go sandbox images move to currently supported
  generations** (`python:3.11-slim` → `3.13-slim`, `node:20-slim` → `24-slim`,
  `golang:1.21-alpine` → `1.27-alpine`), and their entries in `language.list` /
  `GET /api/language` now report `3.13`, `24`, and `1.27` instead of `3.11`, `20`,
  and `1.21`. Node 20 and Go 1.21 had both passed end of life, and these images are
  published for anyone to pull, so the reasoning that moved the C# image applies to
  them as well. Unlike .NET, none of the three offers a roll-forward switch: user
  code that depends on a standard-library module removed since Python 3.11, on a
  native add-on built against the Node 20 ABI, or on a Go toolchain older than the
  image now provides has to move with it. Each image was rebuilt and exercised with
  networking disabled to confirm that the sandbox account still holds UID 1000 and
  that user code still runs offline.
- **`StackExchange.Redis` moves to its 3.x line** (`2.8.16` → `3.1.31`).
  `CodeBeaker.Core` references it directly, so this is a dependency a consumer
  resolves rather than an internal detail. The 3.0 client rewrote its IO layer
  and speaks RESP3 by default, which requires a Redis server of version 6 or
  newer; the public API it exposes is unchanged. `RedisSessionStore` behaves
  the same — verified against a live Redis 7 server — but now calls the
  `Expiration`/`ValueCondition` overload of `SET` rather than the legacy
  `When`/`keepTtl` one, so its write and lock paths resolve to a single method.
- **The repository pins its SDK with `global.json`** (`10.0.100`, rolling
  forward to the latest feature band), so a local build no longer depends on
  whichever SDK happens to be installed.
- **JSON-RPC: `initialize` reports the version the server was actually built
  as.** `protocolVersion` was the constant `"0.2.0"` and had not been touched
  since the first commit, so it kept advertising the same value across two
  releases that changed the wire shape. It is now derived from the assembly
  version, which comes from the same `<Version>` the packages ship with.
- **JSON-RPC: `language.list` items now carry `displayName`, `version`,
  `aliases`, and `dockerImage` instead of `runtime`.** The old `runtime` value
  was the .NET class name of an internal metadata holder (`PythonRuntime`),
  which told a client nothing; the response is now the same shape the REST
  `GET /api/language` endpoint returns.
- **A `shell` command returns one result shape on every runtime.** The Docker
  runtime returned an object of `stdout`, `stderr`, and `exitCode` and reported
  every command that ran to completion as successful, whatever its exit code;
  the Python, Node.js, Deno, Bun, and native runtimes returned standard output
  as a bare string, put standard error in `Error` even when the command
  succeeded, and did not expose the exit code at all. A consumer that read the
  result as a string got nothing from a Docker session, and one that relied on
  `Success` saw failed commands as successful there. Every runtime now returns
  `CommandResult.Result` as the new `ShellCommandOutput` record
  (`CodeBeaker.Commands.Models`: `ExitCode`, `Stdout`, `Stderr`; `exitCode`,
  `stdout`, `stderr` on the wire), `Success` is `ExitCode == 0`, and `Error` is
  `null` on success and the command's standard error on failure — or
  `Command failed with exit code N` when it wrote nothing there. A command
  that did not finish (a timeout, an executable that could not be started)
  still has `Success = false`, `Result = null`, and the reason in `Error`.
  `CommandResult.FromShellOutput` builds this result for anyone implementing a
  runtime. What a consumer has to change depends on which shape it read:
  - *Consumers of the non-Docker runtimes* read standard output from
    `((ShellCommandOutput)result.Result).Stdout` instead of casting `Result` to
    a string, and find standard error in `.Stderr` — on success it is no longer
    copied into `Error`, which is now `null`. A JSON-RPC client reads
    `result.stdout` instead of `result`.
  - *Consumers of the Docker runtime* see `Success = false` (JSON-RPC
    `success: false`) for a non-zero exit, where it used to be `true`.
    Following from that, `ICommandExecutor.ExecuteBatchAsync` now stops at the
    first shell command that exits non-zero, as it already did for every other
    failed command, and the audit log records such a command as a failure at
    `Warning` severity. The JSON shape itself is the one `docs/USAGE.md`
    documented all along, so a JSON-RPC client that read `exitCode` rather
    than `success` needs no change.
  - `SecurityEnhancedEnvironment` applies the output limit
    (`SecurityConfig.MaxOutputLength`) to both streams of a shell result, and
    to a result and its `Error` whether or not the command succeeded. It used
    to truncate only a string result of a successful command, so it would have
    stopped limiting shell output altogether, and a failed command's output was
    never limited.

### Added

- **`write_file` carries binary content.** `WriteFileCommand` has an
  `encoding` property: `Utf8` (the default, and what every existing request
  means) writes `content` as text; `Base64` decodes `content` and writes the
  exact bytes, so an archive or any other non-text input can be placed in a
  session. Content that is not valid base64 fails the command without writing
  anything. Supported wherever `write_file` is (Docker, Deno, Bun).
- **`LanguageCatalog` (`CodeBeaker.Runtimes`) and `LanguageDescriptor`
  (`CodeBeaker.Core.Models`)** — the single source of supported languages:
  canonical name, aliases, display name, sandbox image version, and Docker
  image. `LanguageCatalog.Resolve`/`TryResolve`/`IsSupported` accept a name or
  alias case-insensitively; `IsSupported` takes `string?` and answers `false`
  for `null`.
- **Aliases are honored everywhere, not only by the language endpoints.** A
  Docker session can now be created with `py`, `python3`, `js`, or `node`
  as well as the canonical names; previously the language endpoints advertised
  aliases the Docker runtime then rejected.

### Removed

- **`DEV_GUIDE.md` and six scripts** (`setup-local-dev.ps1`/`.sh`,
  `start-dev.ps1`, `simulate-pipeline.ps1`, `monitor-pipeline.ps1`,
  `test-examples.ps1`). They described a Worker project, a file queue and a REST
  execution endpoint that no longer exist, and failed when followed. The README
  and `docs/` cover setting up, running and testing the current server;
  `scripts/run-all-tests.ps1` and `scripts/test-watch.ps1` now include the
  Commands tests they used to skip.
- **`IRuntime`, `BaseRuntime`, `PythonRuntime`, `JavaScriptRuntime`,
  `GoRuntime`, `CSharpRuntime` (root `CodeBeaker.Runtimes` namespace), and
  `RuntimeRegistry`.** They held only a language name and a Docker image but
  were named as runtimes, so `CodeBeaker.Runtimes.PythonRuntime` collided with
  the execution runtime `CodeBeaker.Runtimes.Python.PythonRuntime` — a consumer
  writing `using CodeBeaker.Runtimes;` silently picked up the metadata class.
  Use `LanguageCatalog` for what they carried; nothing about execution changes,
  since `go` and `csharp` were always executed by `DockerRuntime` and
  `NativeProcessRuntime`, never by the removed types.
- **`Microsoft.AspNetCore.OpenApi` is no longer a dependency of the API
  server.** It was referenced but never called — the OpenAPI document and UI
  come from Swashbuckle — so it only added a package to resolve.
- **`docs/API.md`** — every HTTP path the server routes, in one place: the
  WebSocket endpoint, the language endpoints, the four health probes, and the
  metrics endpoint. It replaces the API reference the documentation site used to
  generate from a list written by hand, and is checked against the running
  application in both directions, so a path it names that the server does not
  serve — or a route it fails to mention — breaks the build.

### Fixed

- **The Docker endpoint is resolved the way the `docker` CLI resolves it**:
  `DOCKER_HOST`, then the active Docker context, then the platform default.
  `DockerRuntime`, `SessionManager` and the API server always used the platform
  default socket, so on a machine whose daemon listens elsewhere (Colima,
  rootless Docker, a remote host) every Docker session failed with "Docker is
  not available" although `docker` itself worked.
- `scripts/build-runtime-images.sh` stopped at the first image with
  `docker: command not found`, because a loop variable overwrote `PATH`.
- **`write_file` on the Docker runtime reported success without writing the
  file.** It piped the content into `tee` and returned as soon as the bytes were
  sent, without closing the process's input, waiting for it to finish, or
  checking its exit code — measured against a real container, nothing landed
  at all, whatever the size. Writes now go through `dd`, told the exact number
  of bytes to read so it finishes without depending on the end of its input (an
  exec's stdin closed right after it starts does not reliably arrive as
  end-of-file — observed as an occasional hang), and the command succeeds only
  when the process exits 0: a path the
  sandbox user cannot write to fails with the error instead of reporting
  success. `Append` mode, previously ignored, now appends. Missing parent
  directories are created, as the Deno and Bun runtimes already did. A path
  beginning with `-` is written as a path, not read as an option.
- **`read_file`, `create_dir` and `copy_file` on the Docker runtime reported
  success whatever happened.** A missing file was read as empty content, and a
  failed `mkdir` or `cp` was reported as done. All three now fail with the
  command's error output when it exits non-zero, and pass paths after `--`.
  `diff` and `apply_patch` read their input files the same way, so a missing
  file now fails them too instead of being treated as empty.
  `copy_file` with `overwrite: false` now leaves an existing destination alone
  (it previously overwrote it).
- **`apply_patch` reported success for a patch that did not apply.** The
  command succeeded whenever it ran, with the failure only inside its result
  (`hunksFailed`). It now fails, with the patch result still attached so the
  failed hunks remain visible. The usage guide's example also pointed
  `targetPath` at a directory; it is the file to patch.
- **`list_files` on the Docker runtime returned an empty tree.** `find` prints
  the starting directory as its first line; the parser took that line as a new
  node and replaced the root with it, so the tree it returned never had
  children. Paths were also split with the host's path separator, so on a
  Windows host no entry found its parent even below the root. The starting
  directory now stays the root, container paths are split on `/`, and a
  failed `find` is judged by its exit code.
- **The Python and Node.js sandbox images could not write to `/workspace`.**
  The directory was created by `WORKDIR` as root, and the images then switch to
  a non-root user, so any file written into the working directory failed with
  a permission error. Both images now hand the directory to their sandbox user,
  as the C# and Go images already did.
- **A shell command on the Node.js or Python runtime could hang forever.** Both
  runtimes read standard output to its end before reading standard error, so a
  command that wrote more to standard error than the OS pipe buffer holds (a
  few KB) blocked on that write while the runtime waited for standard output to
  close. They also applied no timeout to shell commands and ignored the
  command's `workingDirectory` and `env`. Shell commands on the native, Node.js
  and Python runtimes now run through one shared path: both streams are drained
  together, `ResourceLimits.TimeoutSeconds` bounds the command (default 300s;
  the process tree is killed and the result reports `Execution timeout (Ns)`),
  and the command's working directory and environment variables are applied.
- **The AI agent sample did not build, and sent a command the sandbox does not
  run.** It failed a nullability check under the repository's warnings-as-errors
  setting, and its debug-and-fix scenario ran Python through `execute`, which a
  Docker session does not accept, then read `stdout`/`exitCode` from a result
  that has neither. It now runs the file as a `shell` command and reads the
  shell result, and the sample is part of the solution, so every build compiles
  it.
- **`docs/USAGE.md` showed a `read_file` result of `{content, bytes}`**; the
  result is `{path, content}`.
- **The published API reference listed REST endpoints that do not exist.** It
  advertised `POST /api/execute` and `GET /api/execute/:id/status`, which the
  server has never served, and named the language endpoint `GET /api/languages`
  rather than `GET /api/Language`. The list was a constant in the documentation
  site's build script with nothing comparing it to the application. It is now
  `docs/API.md` (see Added) and the comparison is a test.
- **The Python sandbox image was advertised as 3.12; it is `python:3.11-slim`.**
  `GET /api/language`, `language.list`, and the architecture document now say
  3.11. The image itself is unchanged.
- **Docker resource usage is read through the supported stats API and no
  longer reports impossible CPU figures.** Usage was parsed by hand out of a
  raw stream, and a CPU counter that went backwards between two samples
  produced an enormous positive delta instead of zero, because the subtraction
  was unsigned. Counters the daemon omits now read as zero rather than
  throwing. `ResourceUsage.MemoryUsagePercent` and `CpuUsagePercent` are
  plain `double` values, as the type always declared.
- **`Command` models deserialize again on System.Text.Json 9 and later.**
  `Command.Type` was mapped to the JSON property `"type"`, the same name the
  polymorphic type discriminator uses; newer System.Text.Json rejects that
  model with "contains property 'type' that conflicts with an existing metadata
  property name", which surfaced as an internal error on every
  `session.execute`. The property is now excluded from serialization — the
  discriminator alone carries `"type"` on the wire, so the JSON shape a client
  sends and receives is unchanged. Serializing a command as its base type also
  no longer writes `"type"` twice.
- **The documented command types did not match the ones the server accepts.**
  `docs/USAGE.md` named the shell type `execute_shell` (it is `shell`), used
  `execute_code` (it is `execute`), `create_directory` (`create_dir`) and
  `sourcePath`/`destinationPath` on a copy (`source`/`destination`), and
  documented two commands that do not exist at all, `delete_file` and
  `list_directory`. Its `shell` examples also named the executable
  `commandName`, which the server ignores — the property is `command` — so a
  client that copied them sent a command with no executable. `docs/ARCHITECTURE.md` listed seven command types, naming
  the same two non-existent ones and omitting five real ones, and left `Python`
  out of the `RuntimeType` enum it reproduces. Every command type named in the
  documentation now exists, and the architecture document carries the table of
  which runtimes accept which types — support has always varied by runtime, and
  only `shell` is accepted everywhere.

## [0.2.0]

### Removed

- **JSON-RPC: `containerId` is gone from `session/create` and `session/list`
  responses.** It always carried the same value as the environment identifier
  for Docker sessions and was empty for every other runtime, so the only thing
  it actually told a caller was whether the session ran in a container. Use
  `environmentId` for the identifier and the new `runtimeType` for that
  distinction.
- **`Session.ContainerId` and `SessionData.ContainerId`** for the same reason.
  `Session.EnvironmentId` is now documented as the contract: the identifier the
  runtime issues for the execution environment — the container id for Docker,
  a runtime-specific id elsewhere — and the key session reconnection uses.

### Added

- **JSON-RPC: `runtimeType`** on `session/create` and `session/list` responses.
  Neither response previously said which runtime backed a session.
- **`DockerCleanupService` now exposes its sweep interval and maximum container
  age**, with `DefaultCleanupInterval` (1 hour) and `DefaultMaxContainerAge`
  (24 hours) as the documented defaults.

### Changed

- **Docker sessions now get `NetworkMode: bridge` by default**, instead of
  always being created with `none`. The runtime advertised
  `SupportsNetworkAccess: true` while never honoring it, so the isolation was
  accidental rather than configured. Network access follows
  `SecurityConfig.SandboxDisableNetwork`, which defaults to `false` — a session
  created without an explicit security configuration reaches the network. Set
  `SandboxDisableNetwork = true` to keep a container off the network.
- **A session that exceeds its configured memory limit is now terminated.**
  The API host registers the resource monitor that enforces
  `SessionConfig.MemoryLimitMB`: it samples live sessions and closes one that
  goes over its hard limit. Docker sessions already carried that limit as a
  container-level constraint the daemon enforced, so the change is visible on
  the runtimes the kernel does not police — and the monitor closes the session
  rather than leaving a dead environment behind. A consumer that hosts the
  library itself gets the same behavior by registering
  `ResourceMonitoringService`, which nothing did before.
- **`DockerCleanupService` is a `BackgroundService`**, not a one-shot
  `IHostedService`, and its constructor takes `IDockerClient` rather than the
  sealed `DockerClient`.

### Fixed

- **The Bun runtime ran TypeScript as JavaScript.** It picked the temporary file's
  extension by looking for `import`/`export` in the source rather than at the requested
  language, so TypeScript that used neither was written as `.js` — and Bun, which decides
  how to parse a file from its extension, then rejected the type annotations it had just
  been asked to run. The extension now follows `ExecuteCodeCommand.Language`.
- **Command arguments containing spaces were split into several arguments.**
  Every process-spawning runtime joined its argument list into a single command
  line, which is then re-parsed on whitespace, so one argument holding a script
  or a path with spaces reached the child process as several. Through a POSIX
  shell the result was a silent wrong answer rather than an error: `sh -c
  <script>` ran only the fragment before the first space, produced no output and
  still reported success. Arguments are now passed as a list and escaped for the
  platform.
- **Docker containers were never reclaimed and sessions could not be
  reconnected.** The session's environment identifier was a synthetic GUID the
  daemon knew nothing about, so session close silently failed to stop or remove
  the container, and reconnection from another API instance always failed. The
  identifier is now the container's own id.
- **Cross-instance session reconnection is implemented**, including its failure
  paths: a session whose environment is gone is reconciled and its leftover
  container reclaimed, while an environment whose state cannot be determined
  raises rather than being reported as absent.
- **Zombie container cleanup runs on its interval**, not once at process start,
  and a container's age is measured as an absolute instant — it was parsed into
  the host's local time and subtracted from a UTC clock, shifting every age by
  the host's own UTC offset.
- **Shell injection in `ExecuteListFilesAsync`**: the path and pattern were
  concatenated into `sh -c` unquoted.
- Resource-usage history and violation handling, previously left unimplemented
  behind their public surface.
- Documentation links that pointed at files and directories not present in the
  repository, and a quick-start clone URL that 404'd.

### Security

- See the shell-injection fix above.

## [0.1.0]

First release published to nuget.org (`CodeBeaker.Core`, `CodeBeaker.Commands`,
`CodeBeaker.Runtimes`).
