# Platform

The Platform is the single authority for club data, access, media and durable workflow state.
It is a .NET Aspire solution that will hold the REST API, the Management Web UI, persistence
and object storage integration. No application code exists yet.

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
| Deployment definitions | [deploy](deploy/README.md) |
| Tests | [tests](tests/README.md) |

The Management Web UI is served by the Platform in production. It is not deployed as a
separate service or container.

Contracts the Platform publishes to other blocks live in
[`src/shared/platform-api`](../shared/platform-api/README.md), not in this folder.
