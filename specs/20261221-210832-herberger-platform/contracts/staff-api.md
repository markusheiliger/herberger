# Contract: Staff API (`/api/staff/v1`)

**Consumers**: the Staff Manager (`/manager`) and the Staff SDK used inside Detector and Render
Containers (`/job`). **Owner**: the Platform. **Published as**:
`src/shared/platform-api/staff.v1.openapi.yaml` (research R4). All
[HTTP conventions](http-conventions.md) apply.

The Platform only coordinates jobs and stores their results. It never runs detection or
rendering itself (FR-032).

## Manager endpoints (`/manager`, Manager secret)

| Method and path | Purpose | Rules |
|---|---|---|
| `GET /manager/jobs/available` | Discover jobs that can be claimed | Paginated, oldest first. Each item is `{ jobId, kind, requiredCpuCores, requiredMemoryMib, requiresGpu, attemptNumber }`. No club data (User Story 5, scenario 1). Optional filters: `kind`, `maxCpuCores`, `maxMemoryMib`, `gpuAvailable`. |
| `POST /manager/jobs/{jobId}/claims` | Claim a job | `201` with `{ attemptId, jobCredential: "hj_…", claimExpiresAt, platformBaseUrl }`. Returns `409 conflict` when the job was already claimed (exactly one claimant wins, SC-010). A revoked Manager gets `401`. |
| `DELETE /manager/claims/{attemptId}` | Release a claim before starting | Counts as a failed attempt with the reason "released by Manager" |
| `GET /manager/me` | The Manager's own registration | `{ id, displayName, status }` |

The Manager passes `jobCredential` and `platformBaseUrl` to the container it starts. The
credential is valid only for that attempt (FR-029).

## Job endpoints (`/job`, job credential)

The job is identified by its credential; paths never contain a job ID, so the caller cannot
name another job (User Story 5, scenario 5).

| Method and path | Purpose | Rules |
|---|---|---|
| `GET /job` | Job descriptor | `{ jobId, kind, attemptNumber, claimExpiresAt, inputs: [{ inputId, kind, contentType, sizeBytes }], resourceNeeds }`. Render jobs also receive the detection-results input. |
| `GET /job/inputs/{inputId}` | Stream one input | Range requests supported. Only inputs listed in the descriptor; `404` for anything else. |
| `HEAD /job/inputs/{inputId}` | Get the input's headers without streaming it | Same attempt credential and input scope as GET (`401` for an invalid credential, `404` for an input outside the descriptor). See [Media reads](http-conventions.md#media-reads) for bodyless responses, range and conditional requests, and response headers. |
| `POST /job/progress` | Report progress | `{ percent? }`. Renews the claim for 5 more minutes (FR-030). Returns `{ claimExpiresAt }`. |
| `POST /job/artifacts/uploads` | Start an artifact upload session | [Upload sessions](http-conventions.md#upload-sessions). Required `kind` and `contentType` must match the job: `detection-results` and `application/json` for detection, `overlay-video` and `video/mp4` for rendering. |
| `PUT /job/artifacts/uploads/{uploadId}/parts/{partNumber}` | Send or replace one part | Raw body; returns `204`. |
| `GET /job/artifacts/uploads/{uploadId}` | Show upload progress | Returns the session status and received part numbers for resuming. |
| `POST /job/artifacts/uploads/{uploadId}/complete` | Finish the upload | `200` with the completed upload receipt (`uploadId`, `status: "completed"`, `receivedParts`). Repeating completion with an active job credential returns the same receipt. Completion does not publish the artifact. |
| `DELETE /job/artifacts/uploads/{uploadId}` | Cancel an open upload | Returns `204`; the session is `aborted`. |
| `POST /job/outcome` | Report the final outcome | `{ result: "succeeded" \| "failed", artifactUploadIds?: [...], resourceNeedsUnmet?: bool }` → `200` with the stored outcome. Success requires exactly one completed upload of the expected kind owned by this attempt; otherwise the Platform returns `409`. An accepted successful outcome publishes the artifact. A repeated report returns the first stored outcome and changes nothing (FR-031). A report with `resourceNeedsUnmet: true` is recorded as a failure (FR-028a). The Platform writes the failure reason itself from the known cause; Staff send no free text (research R17). |

If `GET /job` cannot load input metadata, known dependency outages return
`503 dependency-unavailable` with `Retry-After`; unexpected failures return `500 unexpected`.
Neither response ends the claim, and the caller can retry while the claim is active.

## Credential lifetime

| Event | Effect on the job credential |
|---|---|
| Outcome reported | Valid only for repeated `POST /job/outcome` calls, which return the stored outcome; all other calls, including `GET /job`, get `401` |
| No progress for 5 minutes | The attempt is `expired` and every call gets `401` |
| Analysis withdrawn | Every call gets `401`, except a repeated `POST /job/outcome` for an attempt that already reported one, which returns the stored outcome (User Story 5, scenario 6) |
| The Manager is revoked | Every call gets `401` |

## Contract tests (FR-041, FR-042)

- **Drift and shape**: the same drift and response-shape checks as the Client API, against
  `staff.v1.openapi.yaml`.
- **Isolation**: a job credential cannot read another job's inputs (`404`), report its
  outcome, call Manager or coaching endpoints (`401`), or be used after it ends (except a
  repeated outcome report).
- **Concurrent claims**: concurrent claims on one job always produce exactly one `201`.
- **Duplicate outcomes**: a duplicate outcome report produces no second artifact and no second
  workflow step.
