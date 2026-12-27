---
title: CodeBeaker
description: Sandboxed code execution for .NET, over Docker, Deno, Bun, Node.js and Python runtimes.
---
# CodeBeaker

A sandboxed code execution platform for .NET. A session is opened once and reused: commands run in
it over WebSocket and JSON-RPC 2.0, or directly from your code through the NuGet packages.

- [Introduction](docs/intro.md) — what it runs, how to install it, and how to start it
- [Usage guide](docs/usage.md) — sessions, commands and settings, with examples
- [Architecture](docs/architecture.md) — the session and runtime core
- [API reference](docs/api/overview.md) — every HTTP path the server answers

The source and the release notes are on [GitHub](https://github.com/iyulab/code-beaker).
