# Herberger.Platform.Api

The Platform's REST API application. In production it also serves the built
[Management Web UI](../Herberger.Platform.ManagementUi/README.md).

Back to [Platform projects](../README.md).

**Belongs here**: HTTP endpoints, authentication and authorization, and hosting of the
Management Web UI.

**Does not belong here**: data access, which belongs in
[Herberger.Platform.Persistence](../Herberger.Platform.Persistence/README.md); object storage
access, which belongs in [Herberger.Platform.Storage](../Herberger.Platform.Storage/README.md);
or contract definitions for other blocks, which belong in
[`src/shared/platform-api`](../../../shared/platform-api/README.md).
