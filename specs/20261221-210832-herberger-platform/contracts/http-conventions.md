# Contract: HTTP Conventions

These rules apply to every Platform HTTP interface: [Client](client-api.md),
[Staff](staff-api.md) and [Management](management-api.md). The OpenAPI documents published in
`src/shared/platform-api` must follow them (research R4).

## Transport and authentication

- **Transport**: Caller-facing API and Management Web UI traffic uses HTTPS in production
  and under Aspire (FR-002). Production can terminate TLS at the Platform or at a trusted
  reverse proxy; the proxy-to-Platform hop can use HTTP, with forwarded headers accepted
  only from the configured immediate peer. Internal `/health/live` and `/health/ready`
  probes can also use HTTP on a cleartext listener. Neither is a public HTTP interface.
  See [Operations: Services](operations.md#services).
- **Authentication** by caller:

  | Caller | Mechanism | Prefix |
  |---|---|---|
  | Management Web UI | Cookie plus antiforgery header `X-XSRF-TOKEN` on unsafe methods | `/api/management/v1` |
  | Desktop Client | `Authorization: Bearer <access token>` | `/api/client/v1` |
  | Staff Manager | `Authorization: Bearer hm_<secret>` | `/api/staff/v1/manager` |
  | Staff Container (via the SDK) | `Authorization: Bearer hj_<credential>` | `/api/staff/v1/job` |

- **Credential checks**: a credential presented on the wrong prefix is rejected with 401.
  Every request re-checks that the caller is still valid (research R2, R3).

## Versioning

- The major version is part of the path (`v1`). Within a major version, changes only add
  things: new optional fields, new endpoints, and new enum values that consumers must
  tolerate.
- A request for an unknown or retired version returns `400` with the problem type
  `unsupported-version` and the versions the Platform supports (FR-007).

## Errors

Every error with a body is an RFC 9457 problem document (`application/problem+json`), except
for the `503` status report from `GET /health/ready` (see [Health](#health)). Ordinary
requests rejected by the readiness gate get `503 not-ready` with `Retry-After`, not the
probe's status report. HEAD responses have no body.

```json
{
  "type": "https://herberger.app/problems/<slug>",
  "title": "Short, user-safe summary",
  "status": 409,
  "detail": "What happened and what the caller can do next.",
  "traceId": "00-…"
}
```

| Status | Problem `slug` | When |
|---|---|---|
| 400 | `validation-failed` | The request is invalid; an `errors` map lists each field |
| 400 | `unsupported-version` | See Versioning |
| 401 | `unauthenticated` | Credentials are missing, invalid, revoked or expired |
| 403 | `forbidden` | The caller is known and the resource's existence isn't sensitive, but the caller's administrator access or team assignments don't allow the action |
| 404 | `not-found` | The resource doesn't exist, or the caller may not know it exists (FR-005) |
| 409 | `conflict` | A version mismatch, or a state that doesn't allow the action (for example, the job is already claimed or a video isn't accepted) |
| 409 | `last-administrator` | The change would remove the last active administrator (FR-012) |
| 412 | `precondition-failed` | A conditional media read failed; refresh the media metadata before retrying |
| 413 | `too-large` | Above the configured media limits |
| 415 | `unsupported-media-type` | The operation expects a JSON body; send it with `Content-Type: application/json` |
| 416 | `range-not-satisfiable` | The requested media range cannot be served; request a valid range or omit it |
| 428 | `precondition-required` | An update was sent without `If-Match` |
| 503 | `not-ready` | Initialization hasn't succeeded (FR-035) |

Problem documents never contain stack traces, SQL, object-store keys or other members' data
(FR-017). Every 401, 403 and 404 caused by authorization is recorded as an Access Denial.

## Collections

- **Request**: lists take `?limit=` (default 50, at most 100) and `?cursor=` (an opaque
  string).
- **Response**: `{ "items": [...], "nextCursor": "…" | null }`. No endpoint returns an
  unbounded list (FR-021).

## Concurrency

- Records that can be edited return an `ETag` holding their version. Updates require
  `If-Match`.
- A missing `If-Match` returns `428`; a stale one returns `409 conflict`.
- **Exceptions** (research R17): a member's own notification setting, where the last write
  wins; Management sign-out and Client logout, which change no editable record. Archiving a
  match does require `If-Match`, but repeating it on an archived match returns `204`.

## Upload sessions

Video uploads ([Client](client-api.md#videos)) and artifact uploads ([Staff](staff-api.md#job-endpoints-job-job-credential))
share the session mechanics but have different completion and publication rules (research R5):

1. **Create**: `POST …/uploads` with `{ "fileName", "sizeBytes", "contentType" }`. The response
   is `201` with `{ "uploadId", "partSizeBytes", "partCount" }`. Staff must also send `kind`:
   `detection-results` with `application/json`, or `overlay-video` with `video/mp4`,
   as required by the job.
2. **Send parts**: `PUT …/uploads/{uploadId}/parts/{partNumber}` with a raw body. The response
   is `204`. Re-sending a part replaces it.
3. **Check progress**: `GET …/uploads/{uploadId}` lists the parts received, so an interrupted
   upload can be resumed.
4. **Complete**: `POST …/uploads/{uploadId}/complete` returns `202` for Client video uploads,
   with `{ videoId, inspectionState: "pending" }`. The video can be tracked by ID, but
   playback requires acceptance. Staff completion returns `200` with the completed upload
   receipt. It does not publish an artifact: publication occurs when the Platform accepts
   a successful job outcome referencing the completed upload. Repeating completion returns
   the same result while the caller remains authorized. If an interrupted replacement
   left storage out of sync with the recorded parts, completion returns `409 conflict`
   without publishing the upload. Resend the part numbers named in the problem detail, then
   retry completion; another conflict can identify any remaining parts.
5. **Cancel**: `DELETE …/uploads/{uploadId}` aborts an open session and removes its parts (`204`).

## Media reads

Media reads support `GET` and `HEAD` with `Range` and `If-Range`. A full response is `200`;
a satisfiable range is `206 Partial Content` unless `If-Range` does not match, in which case
the full response is returned. Both methods retain the media `Content-Type`, the full or
selected `Content-Length`, `Accept-Ranges`, `ETag` and `Last-Modified`, with `Content-Range`
identifying the byte interval and total length on `206`. Successful GET responses stream the
selected bytes. HEAD responses, including errors, never have a body.

`If-None-Match` or `If-Modified-Since` can produce a bodyless `304` with validators
(`ETag`, `Last-Modified`) when supplied by storage. An unmet `If-Match` or
`If-Unmodified-Since` precondition returns `412`, and an unsatisfiable range returns `416`,
retaining `Content-Range: bytes */length` when supplied by storage. An unavailable stored
object or backing service returns `503` with `Retry-After`. These errors return
Platform-authored problems on GET. Object-store locations and error bodies are never exposed
(research R6).

## Health

These endpoints need no authentication and contain no club data:

| Endpoint | Returns |
|---|---|
| `GET /health/live` | `200` while the process is running |
| `GET /health/ready` | `200` with `{ "status": "ready" }`, or `503` with an `application/json` status report (not a problem document). The report contains two strings: `status` (`initializing`, `initialization-failed` or `dependency-unavailable`) and `check` (the name of the check) (FR-039). See [Operations: Readiness](operations.md#readiness). |
