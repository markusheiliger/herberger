# Platform API contracts

Definitions of the Platform's authenticated HTTPS interfaces used by other building blocks.
They are written contract-first as OpenAPI 3.1 documents; the Platform's contract tests fail
when its endpoints drift from them.

Back to [Shared contracts](../README.md).

- **Owner**: [Platform](../../platform/README.md). Only the Platform changes these contracts.
- **Consumers**: [Client](../../client/README.md), the
  [Staff Manager](../../staff/manager/README.md) and the [Staff SDK](../../staff/sdk/README.md).

| Document | Prefix | Consumers |
|---|---|---|
| [client.v1.openapi.yaml](client.v1.openapi.yaml) | `/api/client/v1` | Desktop Client |
| [staff.v1.openapi.yaml](staff.v1.openapi.yaml) | `/api/staff/v1` | Staff Manager (`/manager`), Staff SDK (`/job`) |

The Management Web UI's API is not shared: the Platform keeps its document in
`src/platform/src/Herberger.Platform.Api/openapi/management.v1.openapi.yaml`.

The documents are written in the form the Platform's OpenAPI serializer emits, so its drift
test can compare them exactly: `openapi: 3.1.1`, `"null"` first in type lists, and no
`required: false` on parameters.

The Platform implements both interfaces. The Platform's contract tests check generated
OpenAPI drift, response shapes and access boundaries, including team-scoped Client access
and attempt-scoped job credentials. They verify the provider, not deployment compatibility
or a real Client, Staff Manager or Staff SDK handoff.

**Versioning**: the major version is part of the path. Within a major version, changes only
add things (optional fields, endpoints and enum values consumers must tolerate). A request for
an unknown version gets `400 unsupported-version`.
