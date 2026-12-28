# Herberger.Platform.Api

The Platform's REST API application. In production it also serves the built
[Management Web UI](../Herberger.Platform.ManagementUi/README.md).

Back to [Platform projects](../README.md).

It hosts:

- the Client API (`/api/client/v1`, bearer tokens), the Management API (`/api/management/v1`,
  cookie session with antiforgery) and the Staff API (`/api/staff/v1`, Staff Manager and job
  credentials), each checked against its OpenAPI document by the contract tests. The
  generated document (`/openapi/{client,staff,management}.json`) takes paths, parameters,
  bodies, success statuses and schemas from the endpoints, and the operation IDs, summaries,
  problem responses and descriptions from `Hosting/*ApiContract.cs`; generation fails when the
  two disagree;
- authenticated media reads, streamed from the private object store through YARP;
- one-shot initialization (`initialize`: configuration, migrations, bucket, club) and the
  readiness gate that answers `503 not-ready` until initialization succeeded;
- transport security (TLS or a trusted reverse proxy), security headers, runtime secrets from
  Compose secret files, and the production Management Web UI from `wwwroot`.

The [Build action](../../actions/build/README.md) builds the container image, verifies that it
runs as `app`, and checks `ffmpeg` and `ffprobe`. The [Test action](../../actions/test/README.md)
exercises the Compose stamp, browser security headers, authenticated playback and range
requests. This checks the built application, not a deployment support matrix.

**Belongs here**: HTTP endpoints, authentication and authorization, and hosting of the
Management Web UI.

**Does not belong here**: data access, which belongs in
[Herberger.Platform.Persistence](../Herberger.Platform.Persistence/README.md); object storage
access, which belongs in [Herberger.Platform.Storage](../Herberger.Platform.Storage/README.md);
or contract definitions for other blocks, which belong in
[`src/shared/platform-api`](../../../shared/platform-api/README.md).
