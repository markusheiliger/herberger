# Platform

The Platform is the single authority for club data, access, media and durable workflow state.
It is a .NET 10 solution with three authenticated HTTPS APIs (Client, Management and Staff), the
Management Web UI, PostgreSQL persistence, private object storage, embedded Workflow Core
processing coordination and email delivery. It runs as one Docker Compose stamp per club; Aspire
orchestrates it for local development only.

The [test suites](tests/README.md) cover domain rules, live HTTP contracts, PostgreSQL and
RustFS integration, local orchestration, Compose startup and restart recovery. The
[test action](actions/test/README.md) also runs the Management UI browser suite and measures
Management reads, media range reads and Platform memory on a disposable Compose stamp.
These checks don't qualify any host, CPU architecture or container engine: each release lists
the exact combinations it tested
([release checklist](../../docs/platform-release-checklist.md)).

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
