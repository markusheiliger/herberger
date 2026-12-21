# Platform projects

One folder per Platform project. Each folder owns exactly one area.

Back to the [Platform README](../README.md).

| Folder | Area |
|---|---|
| [Herberger.Platform.AppHost](Herberger.Platform.AppHost/README.md) | Local development orchestration |
| [Herberger.Platform.ServiceDefaults](Herberger.Platform.ServiceDefaults/README.md) | Shared Aspire service defaults |
| [Herberger.Platform.Api](Herberger.Platform.Api/README.md) | REST API |
| [Herberger.Platform.ManagementUi](Herberger.Platform.ManagementUi/README.md) | Management Web UI |
| [Herberger.Platform.Persistence](Herberger.Platform.Persistence/README.md) | Persistence and schema migrations |
| [Herberger.Platform.Storage](Herberger.Platform.Storage/README.md) | Object storage integration |

Tests do not belong here; they go in [`../tests`](../tests/README.md). Contracts for other
blocks go in [`src/shared/platform-api`](../../shared/platform-api/README.md).
