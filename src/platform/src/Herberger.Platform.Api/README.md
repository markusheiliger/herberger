# Herberger.Platform.Api

The Platform's REST API application. In production it also serves the built
[Management Web UI](../Herberger.Platform.ManagementUi/README.md).

Back to [Platform projects](../README.md).

It hosts:

- the Client API (`/api/client/v1`, bearer tokens), the Management API (`/api/management/v1`,
  cookie session with antiforgery) and the Staff API (`/api/staff/v1`, Staff Manager and job
  credentials), each checked against its OpenAPI document by the contract tests;
- authenticated media reads, streamed from the private object store through YARP;
- one-shot initialization (`initialize`: configuration, migrations, bucket, club) and the
  readiness gate that answers `503 not-ready` until initialization succeeded;
- transport security (TLS or a trusted reverse proxy), security headers, runtime secrets from
  Compose secret files, and the production Management Web UI from `wwwroot`.

The [build action](../../actions/build/README.md) builds the production image from
[`Dockerfile`](Dockerfile) and checks its non-root user, FFmpeg and ffprobe. The integration
suite checks initialization, readiness, response security headers and media streaming; the
[test action](../../actions/test/README.md) checks Management reads and media range latency
over HTTPS with that image.

**Belongs here**: HTTP endpoints, authentication and authorization, and hosting of the
Management Web UI.

**Does not belong here**: data access, which belongs in
[Herberger.Platform.Persistence](../Herberger.Platform.Persistence/README.md); object storage
access, which belongs in [Herberger.Platform.Storage](../Herberger.Platform.Storage/README.md);
or contract definitions for other blocks, which belong in
[`src/shared/platform-api`](../../../shared/platform-api/README.md).
