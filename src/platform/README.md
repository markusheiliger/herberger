# Platform

The Platform is the single authority for club data, access, media and durable workflow state.
It is a .NET 10 solution with three authenticated HTTPS APIs (Client, Management and Staff), the
Management Web UI, PostgreSQL persistence, private object storage, embedded Workflow Core
processing coordination and email delivery. It runs as one Docker Compose stamp per club; Aspire
orchestrates it for local development only.

What is built is covered by the unit, contract, integration and Management Web UI suites under
[tests](tests/README.md). Building and testing it doesn't qualify any host, CPU architecture or
container engine: each release lists the combinations it tested
([release checklist](../../docs/platform-release-checklist.md)).

## Reproduce the Platform CI checks locally

From a clean checkout on Linux, work from the repository root. These are development
prerequisites and checks, not a deployment qualification.

1. Follow [Prepare Platform](actions/prepare/README.md). Install the SDK in `global.json`,
   Node.js LTS, Python 3, FFmpeg with `ffprobe`, k6, and OpenSSL; start Docker with Compose
   and cgroup v2. Restore the .NET and npm dependencies and install Playwright Chromium
   and its system dependencies.
2. Follow [Build Platform](actions/build/README.md). Run the .NET formatting and
   warnings-as-errors build, lint, type-check and build the Management Web UI, then build
   `herberger-platform:ci` and check its non-root user, FFmpeg and ffprobe.
3. Follow [Test Platform](actions/test/README.md). Trust the local HTTPS development
   certificate, keeping `SSL_CERT_DIR` set for the integration suite. Run the .NET unit,
   integration (30-minute limit) and contract suites, the UI unit and Playwright suites,
   then the disposable Compose latency and resource gates. The suites automate AppHost
   startup, restart recovery and Compose readiness; no club credentials are needed.

The action READMEs give the local commands in CI order. Publishing the tested image on
`main` is a pipeline step, not a local quality gate.

Back to the [source overview](../README.md).

## Areas

| Area | Folder |
|---|---|
| Local development orchestration | [src/Herberger.Platform.AppHost](src/Herberger.Platform.AppHost/README.md) |
| Shared Aspire service defaults | [src/Herberger.Platform.ServiceDefaults](src/Herberger.Platform.ServiceDefaults/README.md) |
| REST API | [src/Herberger.Platform.Api](src/Herberger.Platform.Api/README.md) |
| Management Web UI | [src/Herberger.Platform.ManagementUi](src/Herberger.Platform.ManagementUi/README.md) |
| Persistence and schema migrations | [src/Herberger.Platform.Persistence](src/Herberger.Platform.Persistence/README.md) |
| Object storage integration | [src/Herberger.Platform.Storage](src/Herberger.Platform.Storage/README.md) |
| Domain rules | [src/Herberger.Platform.Domain](src/Herberger.Platform.Domain/README.md) |
| Processing coordination and media preparation | [src/Herberger.Platform.Processing](src/Herberger.Platform.Processing/README.md) |
| Email delivery | [src/Herberger.Platform.Email](src/Herberger.Platform.Email/README.md) |
| Deployment definitions | [deploy](deploy/README.md) |
| Tests | [tests](tests/README.md) |
| CI setup, build and test steps | [actions](actions/README.md) |

The Management Web UI is served by the Platform in production. It is not deployed as a
separate service or container.

Contracts the Platform publishes to other blocks live in
[`src/shared/platform-api`](../shared/platform-api/README.md), not in this folder.
