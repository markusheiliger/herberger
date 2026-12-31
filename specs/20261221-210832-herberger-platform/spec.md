# Feature Specification: Herberger Platform

**Feature Branch**: `main` (no feature branch created)

**Created**: 2026-12-21

**Status**: Implemented

**Input**: User description: "Create a feature specification titled “Herberger Platform.” Use docs\\Herberger-Fundamental-Architecture.svg, its companion Markdown document, and the repository constitution as sources. Build on the existing source layout under src\\platform. Create the specification only; do not generate a plan, tasks, or application code. The Platform is the single authority for a club’s data, access, media, and durable processing state. Write prioritized user stories and measurable acceptance scenarios for these Platform responsibilities: Club administration and coaching access: Administrators use the Platform-hosted Management Web UI to manage the club. The desktop Client uses the authenticated HTTPS REST API to work with teams, matches, video, and analysis. Keep the Web UI focused on administration, not coaching. Publish cross-component contracts under src\\shared\\platform-api. Processing coordination: Trusted Staff Managers authenticate, discover, and claim work. Detector and Render Containers use the Staff SDK to access only their assigned jobs and media, and report outcomes to the Platform. Specify how workflow progress and results remain visible and how durable state survives a Platform restart. The Manager supervises containers; the Platform coordinates their work but does not implement their processing. Private media: The Platform stores video and artifacts privately and authorizes and streams reads on behalf of callers. Clients and Staff never receive direct PostgreSQL or object-store access. Distinguish Platform-side media inspection and preparation from Client-side camera normalization and Staff-side detection and rendering. Operation: An operator deploys one Docker Compose stamp per club. One-shot initialization, including application migrations, must succeed before the Platform reports ready. Use runtime Compose secrets. The Platform serves the production Management Web UI itself and uses an operator-configured external SMTP relay for email. Preserve the documented architecture decisions: Linux-based ASP.NET Core on .NET 10 LTS; React, TypeScript, and Vite for the Management Web UI; Aspire and Vite for local development; embedded Workflow Core; PostgreSQL for metadata and workflow state; Dapper with CQRS and FluentMigrator; RustFS as the default replaceable S3-compatible store via AWSSDK.S3; YARP for authenticated media reads; ffprobe and FFmpeg supervised from .NET; and MailKit with Fluid templates. Do not introduce a separate production UI container, workflow server, broker, or cache. Include acceptance scenarios for denied access, job isolation, streamed media, workflow recovery, and readiness after initialization failure. Apply the constitution’s accessibility and responsiveness targets to the Management Web UI. Flag consequential gaps for clarification rather than inventing the role matrix, job retry and claim-expiry rules, media retention, notification triggers, or infrastructure support claims. The desktop Client, Staff Manager, Staff SDK, and processing containers are out of scope except for their Platform-facing contracts."

## Dependencies

- [Source Layout by Building Block](../20261221-190308-src-building-blocks/spec.md): source layout in place before implementation begins

## Supersedes

- [Deterministic Keyboard Administration Regressions](../20261228-144758-deterministic-keyboard-regressions/spec.md): written against the unmerged first implementation; the keyboard-only walkthrough now runs in the default browser suite with deterministic fixtures, without retries or quarantine (research R18)

## Sources and Scope

This specification is derived from the
[Fundamental Architecture](../../docs/Herberger-Fundamental-Architecture.md) (including its
[diagram](../../docs/Herberger-Fundamental-Architecture.svg)) and the
[constitution](../../.specify/memory/constitution.md). It builds on the source layout defined in
[Source Layout by Building Block](../20261221-190308-src-building-blocks/spec.md): Platform work
lives under `src/platform`, and contracts the Platform publishes to other components live under
`src/shared/platform-api`.

**In scope**: the Platform's behavior as the single authority for one club's data, access, media
and durable processing state; the Management Web UI it serves; and the Platform-facing contracts
used by the desktop Client, the Staff Manager and the Staff SDK.

**Out of scope**: the internal behavior of the desktop Client (including camera normalization),
the Staff Manager (including container supervision), the Staff SDK, and the Detector and Render
Containers (including detection and rendering). Only their interactions with the Platform are
specified here.

**Affected components and boundaries** (constitution Principle V): the Platform and the
Management Web UI it serves are changed. The boundaries affected are the Platform's
authenticated HTTPS interfaces to the desktop Client, the Staff Manager and the Staff SDK
(Principle II), and the Platform's exclusive access to its database, object store and one-shot
initialization (Principle III). No Client, Staff Manager, Staff SDK or Staff Container behavior
is changed.

## Clarifications

### Session 2026-12-21

- Q: Which member roles exist and what may each do? → A: Club administrator (all administration) and coach (only assigned teams); no further roles. (Refined below: administrator access is a flag on top of coaching.)
- Q: How long are videos and artifacts kept, and what happens on archive? → A: Kept until an administrator deletes them; archiving hides but keeps them.
- Q: When does a claim expire and how are jobs retried? → A: Claim expires after 5 minutes without a progress report; up to 3 attempts by any Manager, then the job fails.
- Q: Should coaches be emailed when an analysis finishes or fails? → A: Only the coach who requested the analysis is emailed, when it completes or finally fails.
- Q: Should club administrators be emailed when processing jobs fail? → A: All administrators are emailed only when a job finally fails after all 3 attempts.
- Q: When the Platform can't deliver an email, should administrators get an email about it? → A: No; delivery failures are shown and can be retried in the Management Web UI only.
- Q: When an administrator revokes a Staff Manager, who should be emailed? → A: The contributor's contact address recorded when the Manager was registered.
- Q: Can members turn off the notification emails they receive? → A: Yes; each member can turn notification emails on or off; invitations and account recovery are always sent.
- Q: Can one club member be both a club administrator and a coach, using one account? → A: Yes; administrator access is a flag on top of coaching. Any member coaches the teams they are assigned to, and administrators additionally use the Management Web UI.

### Session 2026-12-31

- Q: When a job attempt fails, which of the Platform's own log entries for that attempt should administrators be able to read in the Management Web UI? → A: An attempt history kept in the database (claim, each progress report, uploads, claim expiry, the outcome, and every request the Platform rejected for the attempt with its error type), shown to administrators with the trace ID next to the job log and deleted with the video. (Refined by the answers below: rejected requests and progress reports are grouped.)
- Q: How should an attempt's history stay bounded when a faulty or hostile job sends many rejected requests? → A: Rejected requests are grouped per attempt and error type, with a count and the first and last time; all other events stay individual entries.
- Q: How should the Platform record a job's progress reports in the attempt's history? → A: As one grouped entry per attempt with a count, the first and last time, and the last reported percentage; the claim, uploads, claim expiry and the outcome stay individual entries.
- Q: Should requests the Platform rejects from a Staff Manager about an attempt also appear in that attempt's history? → A: Yes, only from the Manager holding the claim, grouped by error type like the job's rejections; calls naming an attempt the Manager does not hold go to the access-denial audit.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Operator Brings a Club Stamp Online Safely (Priority: P1)

As an operator, I want to deploy one Platform stamp for a club, supply its secrets at runtime,
and have the Platform report ready only after its initialization has succeeded, so that no user
or Staff Manager ever works against a partially initialized system.

**Why this priority**: Every other story depends on a running, correctly initialized Platform. A
stamp that reports ready with an incomplete schema can corrupt club data.

**Independent Test**: Deploy a fresh stamp, observe readiness during and after initialization,
then repeat with a deliberately failing initialization step and with a missing secret.

**Acceptance Scenarios**:

1. **Given** a fresh stamp with all required secrets supplied at runtime, **When** the operator
   starts it, **Then** initialization (including application migrations) runs once, completes,
   and only then does the Platform report ready.
2. **Given** an initialization step fails, **When** the operator starts the stamp, **Then** the
   Platform never reports ready, rejects all API, Web UI and Staff requests with a "not ready"
   response, and the operator can see which initialization step failed and why.
3. **Given** a required secret is missing or unreadable, **When** the stamp starts, **Then**
   startup fails with a message naming the missing secret (never its value) and the Platform
   does not report ready.
4. **Given** a stamp already initialized at the current schema version, **When** it restarts,
   **Then** initialization completes without changing existing data and the Platform reports
   ready again.
5. **Given** a stamp at an older schema version, **When** a newer Platform release starts,
   **Then** pending migrations are applied in order before readiness, and a failed migration
   leaves the Platform not ready rather than serving requests.

---

### User Story 2 - Administrator Manages the Club (Priority: P1)

As a club administrator, I want to manage the club's members, their access, and the club's teams
in a browser, so that coaches can start working and people who leave lose access promptly.

**Why this priority**: Without accounts and access, no coach or contributor can use Herberger.
Administration is also where access mistakes are most costly.

**Independent Test**: Sign in to the Management Web UI as an administrator, invite a member,
assign access, create a team, then revoke the member's access and confirm they are rejected.

**Acceptance Scenarios**:

1. **Given** an administrator is signed in, **When** they invite a person by email and choose
   whether to grant administrator access, **Then** the invitation is sent through the club's
   configured mail relay and the person can activate an account with exactly that access.
2. **Given** an administrator, **When** they create, rename or archive a team or assign coaches
   to it, **Then** the change is visible to affected coaches through the Client interface on
   their next request.
3. **Given** a member whose access has been revoked, **When** they make any further request,
   **Then** the request is rejected and no club data is returned.
4. **Given** a signed-in coach without administrative rights, **When** they open the Management
   Web UI or call an administrative operation, **Then** access is denied with a message stating
   they lack permission and whom to contact.
5. **Given** any administrative action, **When** it is submitted, **Then** the UI acknowledges
   it within 100 ms and shows a final success or failure state.
6. **Given** the Management Web UI, **When** it is used by keyboard only, **Then** every
   administrative task can be completed, and automated accessibility checks find no WCAG 2.2
   Level AA violation on any page. Use with assistive technology is reviewed at release
   (SC-007).
7. **Given** the Management Web UI, **When** an administrator looks for coaching features
   (match preparation, video review, presentation), **Then** none are offered; those remain in
   the desktop Client.
8. **Given** a member with administrator access who is also assigned to one team, **When** they
   sign in to the desktop Client with the same account, **Then** they can work with exactly that
   team and are denied every other team, just like any other coach.

---

### User Story 3 - Coach Works With Teams, Matches and Video (Priority: P1)

As a coach using the desktop Client, I want to read my teams, create and update matches, upload
match video, and play back video and analysis results, so that I can prepare matches and review
footage with my team.

**Why this priority**: This is the core value Herberger provides to coaches; the Platform must
expose it before analysis has any purpose.

**Independent Test**: Using only the published Platform contract, act as a coach to list teams,
create a match, upload a video, and stream it back, then attempt the same on a team the coach
is not assigned to.

**Acceptance Scenarios**:

1. **Given** an authenticated coach, **When** the Client requests teams and matches, **Then**
   only data the coach is permitted to see is returned, in pages of bounded size.
2. **Given** an authenticated coach with access to a match, **When** the Client uploads a
   video for that match, **Then** the Platform stores it privately, inspects it, and reports
   whether it was accepted or rejected with a reason the coach can act on.
3. **Given** an uploaded video that the Platform's inspection cannot read or that violates
   stated media limits, **When** inspection completes, **Then** the video is marked rejected and
   the coach is told what is wrong and what to do next.
4. **Given** an accepted video or artifact, **When** an authorized coach plays it, **Then** the
   Platform streams it and supports seeking without the Client first downloading the whole file.
5. **Given** a coach without access to a match, **When** they request its data or media,
   **Then** the request is denied and no data, metadata, or confirmation of existence is
   revealed beyond a standard denial.
6. **Given** any request without valid authentication, **When** it reaches the Platform,
   **Then** it is rejected before any club data is read.

---

### User Story 4 - Coach Requests and Follows Video Analysis (Priority: P2)

As a coach, I want to request analysis of an accepted match video and follow its progress until
the detection results and overlay video are available, so that I can review analysis with my
team.

**Why this priority**: Analysis is a key differentiator but depends on Stories 1–3 and on
trusted contributors supplying compute.

**Independent Test**: Request analysis for an accepted video, let a test Staff Manager complete
the detection and render jobs through the Platform contract, and observe progress and final
results from the Client contract.

**Acceptance Scenarios**:

1. **Given** an accepted video, **When** a coach requests analysis, **Then** the Platform records
   a durable analysis workflow and creates the first job (detection), with its declared resource
   needs, available for claiming.
2. **Given** an analysis in progress, **When** the coach checks its status, **Then** they see the
   current stage (waiting, detecting, rendering, completed, failed) and when it last changed.
3. **Given** detection has completed successfully, **When** its result is recorded, **Then** the
   Platform creates the render job, and on its success records the overlay video as an artifact
   linked to the match.
4. **Given** a job fails, **When** the failure is reported, **Then** the analysis shows a failure
   state with a reason the coach can understand and the next available action.
5. **Given** a completed analysis, **When** an authorized coach opens it, **Then** detection
   results and the overlay video are available, and the overlay video streams as in Story 3.
6. **Given** an analysis completes or finally fails, **When** its outcome is recorded, **Then**
   only the coach who requested it receives one email about that outcome (unless they have
   turned notification emails off), and other coaches of the team receive none.
7. **Given** a job fails, **When** that failure is retried, **Then** no email is sent; **When**
   its last allowed attempt fails, **Then** every active administrator who has not turned
   notification emails off receives one email naming the job and the failure reason.

---

### User Story 5 - Trusted Contributor Supplies Compute Without Seeing Other Data (Priority: P2)

As a trusted contributor running a Staff Manager, I want my Manager to authenticate, discover
available jobs, and claim work, and I want each container to receive access only to its own job,
so that I can help my club without being given access to the rest of its data.

**Why this priority**: Staff run on hardware the club does not control. Job isolation is the
main protection for club data on that hardware.

**Independent Test**: Register a Staff Manager, let it claim a detection job, and verify with
the job's credential that only that job's inputs can be read and only that job's outcome can be
reported; verify that every other request is denied.

**Acceptance Scenarios**:

1. **Given** an administrator has registered a contributor's Staff Manager, **When** the Manager
   authenticates, **Then** it may list jobs available for claiming but receives no club data
   beyond what job discovery requires.
2. **Given** an unregistered or revoked Staff Manager, **When** it calls any Staff operation,
   **Then** the call is denied; **When** an administrator revokes a Manager, **Then** the
   contributor's registered contact address receives one email saying the registration was
   revoked, without club data.
3. **Given** two Managers try to claim the same job, **When** both requests arrive, **Then**
   exactly one claim succeeds and the other is told the job is no longer available.
4. **Given** a claimed job, **When** the Manager starts its container, **Then** the container
   receives a credential scoped to that job alone.
5. **Given** a job-scoped credential, **When** it is used to read the job's input media and
   write the job's outcome, **Then** both succeed; **When** it is used for any other job, any
   other media, or any administrative or coaching operation, **Then** the request is denied.
6. **Given** a job has finished (succeeded, failed or been withdrawn), **When** its job-scoped
   credential is used again, **Then** the request is denied, except a repeated outcome report,
   which returns the stored outcome without changing anything (FR-031).
7. **Given** a Manager stops reporting progress on a claimed job, **When** the claim expires
   under the claim-expiry rule, **Then** the job becomes available to claim again or fails,
   according to the retry rule, and the original credential stops working.

---

### User Story 6 - Work Survives a Platform Restart (Priority: P2)

As an operator, coach or contributor, I want analysis workflows and their results to survive a
Platform restart, so that no submitted work or completed result is silently lost.

**Why this priority**: Club stamps run on modest, self-managed hardware where restarts are
routine; durable workflow state is a constitutional requirement.

**Independent Test**: Start several analyses at different stages, restart the Platform, and
verify every workflow is in a consistent state and continues after the Platform is ready again.

**Acceptance Scenarios**:

1. **Given** workflows in waiting, claimed and completed states, **When** the Platform restarts
   and becomes ready, **Then** each workflow shows the same state it had before the restart, and
   no completed result is lost.
2. **Given** a job claimed before the restart whose Manager keeps reporting afterwards, **When**
   the Platform is ready again, **Then** the job's outcome is accepted and the workflow
   continues.
3. **Given** a job claimed before the restart whose Manager never returns, **When** its claim
   expires, **Then** the job is handled by the same claim-expiry and retry rule as without a
   restart.
4. **Given** an outcome reported twice (for example, retried across a restart), **When** the
   duplicate arrives, **Then** the workflow advances only once and no duplicate artifact appears.

---

### User Story 7 - Developer Runs the Platform Locally (Priority: P3)

As a contributor developing the Platform, I want one command to start the Platform with its
database, object store and Management Web UI locally, so that I can change and test it without
a production deployment.

**Why this priority**: Required for productive development but not for any club using the
product.

**Independent Test**: On a development machine, start local orchestration and use the
Management Web UI and Client contract against it.

**Acceptance Scenarios**:

1. **Given** a development machine with the documented prerequisites, **When** a contributor
   starts local orchestration, **Then** the Platform, its database, its object store and the
   Management Web UI start together, and the Platform reports ready after initialization.
2. **Given** local orchestration, **When** the contributor runs Staff components, **Then** they
   run separately and reach the Platform only through its published contract.

---

### Edge Cases

- An upload is interrupted part-way: no partial media is treated as accepted, and the coach can
  retry the upload.
- A video is deleted, or its match or team is archived, while analysis is running: the workflow ends in a
  withdrawn state and outstanding job credentials stop working.
- The object store is unreachable while the database is reachable (or the reverse): the
  Platform reports itself unhealthy, rejects affected operations with a retryable error, and
  does not record media as stored when it is not.
- The mail relay is unreachable or rejects a message: the triggering action still completes,
  the delivery failure is recorded, and an administrator can see it and retry it in the
  Management Web UI; no further email is sent about the failure.
- A job's outcome refers to inputs or artifacts outside the job: it is rejected.
- A media read is cancelled or seeks repeatedly: the Platform stops reading stored media
  promptly and does not buffer whole files in memory.
- A collection is very large (for example, many matches): it is always returned in bounded
  pages.
- The Platform's clock or a Manager's clock drifts: claim expiry is determined by the Platform
  alone.
- An administrator revokes their own administrative access: the Platform prevents the last
  remaining administrator from losing administrative access.

## Requirements *(mandatory)*

### Functional Requirements

#### Authority, access and contracts

- **FR-001**: The Platform MUST be the single source of truth for one club's data, access,
  media and processing workflow state. The desktop Client, Staff Manager and Staff Containers
  MUST NOT hold authoritative copies.
- **FR-002**: Every caller (Management Web UI, desktop Client, Staff Manager, Staff Container)
  MUST reach the Platform only through authenticated, encrypted HTTPS interfaces.
- **FR-003**: Every request MUST be authorized against the calling member's administrator access
  and team assignments, the Staff Manager's registration, or the job-scoped credential before
  any club data is read or changed.
- **FR-004**: Every member MUST be able to coach: in the desktop Client, a member may access only
  the teams they are assigned to (and those teams' matches, videos and analyses) and MUST NOT see
  or change data of other teams. A member MAY additionally have **administrator access**, which
  permits all club-administration tasks in the Management Web UI but grants no extra access in
  the desktop Client. One account therefore serves a person who both administers the club and
  coaches. "Coach" in this specification means a member acting through the desktop Client.
- **FR-005**: Denied requests MUST NOT reveal protected data or whether a protected resource
  exists beyond a standard denial, and MUST be recorded for administrators to review.
- **FR-006**: Every interface consumed by the desktop Client, the Staff Manager or the Staff SDK
  MUST be defined as a published contract in `src/shared/platform-api`, owned by the Platform,
  documented where it is defined, and verified by contract tests.
- **FR-007**: Contract changes MUST be versioned so that an older Client, Staff Manager or Staff
  SDK receives a clear "unsupported version" error rather than undefined behavior.

#### Club administration (Management Web UI)

- **FR-008**: Administrators MUST be able to invite members by email, grant and remove
  administrator access, assign members to teams as coaches, and revoke access, with revocation
  effective on the member's next request.
- **FR-009**: Administrators MUST be able to create, rename and archive teams.
- **FR-010**: Administrators MUST be able to register, view and revoke trusted contributors'
  Staff Managers, recording a contact email address for each registration, and see which jobs
  each has claimed.
- **FR-011**: Administrators MUST be able to see the state of analysis workflows and email
  delivery failures for the club.
- **FR-012**: The Platform MUST prevent removal of the last administrator.
- **FR-013**: The Management Web UI MUST offer only club-administration tasks; match preparation,
  video review and team presentation MUST remain in the desktop Client.
- **FR-014**: The Management Web UI MUST be served by the Platform itself in production, not by
  a separate service or container.
- **FR-015**: The Management Web UI MUST meet WCAG 2.2 Level AA, including keyboard operability
  and sufficient contrast, MUST use the same domain terms (club, team, match, job, artifact)
  as the Platform contracts and documentation, and MUST follow the interaction patterns and
  visual conventions shared with the desktop Client rather than introducing new ones where an
  existing one fits (constitution Principle VIII).
- **FR-016**: The Management Web UI MUST acknowledge every user action within 100 ms and
  SHOULD complete it within 1 s; longer work MUST continue in the background with visible
  progress and a final success or failure state.
- **FR-017**: User-facing error messages MUST state what happened and what the user can do
  next, and MUST NOT expose stack traces, internal identifiers or other members' data.

#### Coaching access (desktop Client contract)

- **FR-018**: Authorized coaches MUST be able to read their teams and create, update and archive
  matches for those teams.
- **FR-019**: Authorized coaches MUST be able to upload video for a match; uploads MUST be
  resumable or safely retryable, and partial uploads MUST NOT be treated as accepted.
- **FR-020**: Authorized coaches MUST be able to request analysis of an accepted video and read
  its status, detection results and overlay video.
- **FR-021**: All collections MUST be returned in bounded pages or streamed; no endpoint may
  return an unbounded result set.

#### Private media

- **FR-022**: Video and artifacts MUST be stored privately; no caller other than the Platform
  may access the database or the object store directly.
- **FR-023**: Every media read MUST be authorized by the Platform and streamed on the caller's
  behalf, MUST support seeking (byte ranges), and MUST NOT buffer whole files in memory.
- **FR-024**: After an upload, the Platform MUST inspect the video to validate it and record its
  technical properties (such as duration, resolution and format), and MUST prepare any derived
  media needed for playback or processing. This inspection and preparation is distinct from
  Client-side camera normalization (which happens before upload) and from Staff-side detection
  and rendering (which happen in Staff Containers).
- **FR-025**: Videos that fail inspection MUST be marked rejected with a reason and MUST NOT be
  offered for analysis.
- **FR-026**: Videos, derived media and artifacts MUST be kept until an administrator deletes
  them. Archiving a match or team MUST hide its media from coaches without deleting it, and a
  member leaving MUST NOT delete media. Deletion by an administrator MUST remove the stored media
  and MUST require confirmation.

#### Processing coordination

- **FR-027**: The Platform MUST model each analysis as a durable workflow of jobs (detection,
  then rendering) whose state survives Platform restarts.
- **FR-028**: Registered Staff Managers MUST be able to authenticate, discover jobs available
  for claiming, and claim a job; a job MUST be claimable by at most one Manager at a time.
- **FR-028a**: Every job MUST declare its expected resource needs (CPU, memory and whether a GPU
  is required) in the published contract, so a Manager can claim only work it can run. When a
  job reports that its needs were not met, the Platform MUST record it as failed with that
  reason rather than as succeeded or degraded (constitution Principle IX).
- **FR-029**: For each claimed job, the Platform MUST issue a credential that grants access only
  to that job's inputs and to reporting that job's progress and outcome, and that stops working
  when the job finishes, is withdrawn or its claim expires.
- **FR-030**: A claim MUST expire when the Platform has received no progress report for the job
  for 5 minutes. A failed or expired job MUST become available to any registered Manager again,
  up to 3 attempts in total; after the third unsuccessful attempt the job and its workflow MUST
  be marked failed.
- **FR-031**: The Platform MUST accept job outcomes idempotently: a duplicate report MUST NOT
  advance a workflow twice or create duplicate artifacts.
- **FR-032**: The Platform MUST NOT perform detection or rendering itself; it MUST only
  coordinate the jobs and store their results.
- **FR-033**: Workflow stage, last change time, failure reason and results MUST be visible to
  authorized coaches for their matches. Administrators MUST see the stage, last change time,
  failure reason and each result's kind and size for the whole club; reviewing result content
  stays in the desktop Client (FR-013). Administrators MUST also be able to read the log a job
  attempt uploaded, and the attempt's history, without access to the Staff machine or the
  stamp's host; coaches never see either (constitution Principle XI). The history records the
  claim, each upload, claim expiry and the outcome as individual entries. It groups the
  attempt's progress reports into one entry with a count, the first and last time and the last
  reported percentage, and groups the requests the Platform rejected for the attempt (made with
  the job's credential or by the Manager holding the claim) by error
  type, with a count and the first and last time, so a job reporting often or retrying a
  rejected request cannot grow it without bound. It
  is kept under the attempt's trace ID and removed with the video (FR-026).

#### Operation

- **FR-034**: Each club MUST be served by its own stamp; a stamp MUST NOT hold data for more than
  one club.
- **FR-035**: Initialization, including application schema migrations, MUST run as a one-shot
  step before the Platform serves requests; the Platform MUST NOT report ready, and MUST reject
  requests, until initialization has succeeded.
- **FR-036**: Initialization MUST be safe to repeat: running it on an up-to-date stamp MUST NOT
  change data.
- **FR-037**: Deployment secrets MUST be supplied at runtime and MUST NOT be committed to
  source control or written to logs.
- **FR-038**: The Platform MUST send email only through an operator-configured external mail
  relay, using templates shipped with the Platform. Email MUST support member invitations,
  account recovery, and the notification triggers in FR-038a; no other event sends email.
- **FR-038a**: The Platform MUST send these notification emails:
  - **Analysis completed or finally failed**: only the coach who requested the analysis is
    emailed. No email is sent if that coach's access has been revoked or they are no longer
    assigned to the match's team at that time.
  - **Job finally failed** (after its last allowed attempt): every active administrator is
    emailed with the job, its analysis and the failure reason. Earlier failed attempts that
    are retried send no email.
  - **Email delivery failed**: no email is sent. The failure is recorded and shown to
    administrators in the Management Web UI, where they can retry the delivery (FR-011).
  - **Staff Manager revoked**: the contributor's contact address recorded at registration is
    emailed that the Manager's registration was revoked. The email contains no club data.
- **FR-038b**: Each member MUST be able to turn their own notification emails (the analysis and
  job-failure emails in FR-038a) on or off, coaches through the Client contract and
  administrators through the Management Web UI; the setting is on by default. Invitation and
  account-recovery emails MUST always be sent, and the Staff Manager revocation email is not
  affected because contributors' contact addresses are not member accounts.
- **FR-039**: The Platform MUST expose health and readiness information that distinguishes
  "initializing", "initialization failed", "ready" and "dependency unavailable".
- **FR-040**: Contributors MUST be able to start the Platform, its database, its object store
  and the Management Web UI locally with one command; Staff components run separately.

#### Verification (constitution Principles V and VII)

- **FR-041**: Contracts MUST be verified by contract tests for every Platform interface consumed
  by another component: the Client, Staff Manager, Staff SDK and Management Web UI (SC-009,
  constitution Principle VII).
- **FR-042**: Access control MUST be verified by tests that show unauthenticated callers,
  revoked members, coaches outside their teams, revoked Managers, and job credentials used
  outside their job or after it ends are all rejected (SC-003).
- **FR-043**: Initialization MUST be verified by tests that show readiness stays withheld after
  a failed migration, a failed initialization step and a missing secret (SC-001).
- **FR-044**: Persistence, migrations and object-store access MUST be verified by integration
  tests against real or containerized dependencies, not mocks of them.
- **FR-045**: Support claims MUST be verified by publishing, for each release, only the
  deployment combinations actually tested; this specification makes no support claim.

### Architecture Constraints

These decisions are already settled by the Fundamental Architecture and constitution. Planning
MUST preserve them; changing any of them is an architecture change under constitution
Principle V.

- The Platform runs as a Linux-based ASP.NET Core application on .NET 10 LTS.
- The Management Web UI is a React, TypeScript and Vite single-page app, built and served by the
  Platform in production; there is no separate production UI container.
- Local development uses .NET Aspire with the Vite development server.
- Workflow Core is embedded in the Platform. No separate workflow server, message broker or
  cache is introduced.
- PostgreSQL stores club metadata and durable workflow state; data access uses Dapper with
  CQRS-style commands and queries; schema changes are FluentMigrator migrations run by the
  one-shot initialization.
- RustFS is the default S3-compatible object store, accessed only through the S3 API via the
  AWS SDK for .NET (`AWSSDK.S3`) so that it remains replaceable.
- Authenticated media reads are proxied by the Platform using YARP.
- Media inspection and preparation use `ffprobe` and FFmpeg supervised from .NET.
- Email uses MailKit over an operator-configured SMTP relay, with Fluid (Liquid) templates.
- Deployment uses Docker Compose (Platform, PostgreSQL, RustFS and one-shot initialization) with
  key-per-file Compose secrets.
- The allowlist-based HTML sanitizer remains unselected; this specification does not select it.
- GPU combinations for Staff work are unqualified; job resource declarations (FR-028a) do not
  imply that any GPU setup is supported.
- Responsibilities map to the existing `src/platform` areas: REST API, authorization and
  Web UI hosting in `Herberger.Platform.Api`; the Web UI in `Herberger.Platform.ManagementUi`;
  data access and migrations in `Herberger.Platform.Persistence`; object storage in
  `Herberger.Platform.Storage`; local orchestration in `Herberger.Platform.AppHost` and
  `Herberger.Platform.ServiceDefaults`; Compose definitions in `deploy`; tests in `tests`
  (unit, integration, contract); published contracts in `src/shared/platform-api`.

### Key Entities *(include if feature involves data)*

- **Club**: The single organization a stamp serves; owns all other data in the stamp.
- **Member**: A person with an account in the club; may have administrator access, has a
  notification-email setting (on by default) and team assignments for the teams they coach; may
  be invited, active or revoked.
- **Team**: A group within the club that coaches are assigned to; may be archived.
- **Match**: A fixture belonging to a team; has videos and analyses.
- **Video**: Uploaded match footage; has an inspection state (pending, accepted, rejected),
  technical properties, and derived media.
- **Artifact**: A stored result produced by processing, such as detection results or an overlay
  video; linked to the analysis and match that produced it.
- **Analysis Workflow**: The durable record of an analysis request for one video; has a stage,
  history, failure reason and results.
- **Job**: One unit of work within a workflow (detection or render); has a state (available,
  claimed, succeeded, failed, withdrawn), declared resource needs, the claiming Manager, claim
  expiry and attempt count.
- **Job Attempt**: One claim of a job by a Manager; has its trace ID, outcome and failure
  reason, an optional uploaded job log, and its history of Platform-recorded events (FR-033).
- **Staff Manager Registration**: A trusted contributor's Manager that may discover and claim
  jobs; has the contributor's contact email address; may be active or revoked.
- **Job Credential**: A short-lived credential scoped to exactly one claimed job.
- **Email Delivery**: A record of an email the Platform attempted to send and its outcome.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: In 100% of tested startups, including those with a failed initialization step or
  a missing secret, the Platform never reports ready or serves a request before initialization
  has succeeded.
- **SC-002**: An operator can bring a fresh club stamp from deployment to ready by following
  the documented steps in under 30 minutes. This is a release acceptance check
  ([quickstart](quickstart.md) §7.1): whether the documentation is enough without help can only
  be shown by a person following it unaided.
- **SC-003**: In access-control tests, 100% of requests from unauthenticated callers, revoked
  members, revoked Managers, members without permission, and job credentials used outside their
  job are rejected without returning protected data.
- **SC-004**: After a Platform restart with analyses at every stage, 100% of workflows show the
  same state as before the restart and no completed result is lost; workflows continue within
  1 minute of the Platform becoming ready again.
- **SC-005**: An authorized coach can start playback of an accepted video, or seek within it,
  within 2 seconds on a Compose stamp under each of two reference network profiles applied to the stamp's Client traffic: a wired club LAN (100 Mbit/s, 5 ms added round-trip latency) and club Wi-Fi (50 Mbit/s, 20 ms added round-trip latency, 0.1% packet loss). The same measurement on a club's
  own network and playback device is a release acceptance check ([quickstart](quickstart.md)
  §8): only that club's hardware and network can show the result there.
- **SC-006**: Every Management Web UI action is acknowledged within 100 ms and 95% complete
  within 1 second; longer work shows progress and a final result.
- **SC-007**: Automated accessibility checks (axe) report no WCAG 2.2 Level AA violation on any
  Management Web UI page, and an automated keyboard-only test completes every administrative
  task. A review with assistive technology is a release acceptance check
  ([quickstart](quickstart.md) §7.2): screen-reader operation, meaningful focus order and
  understandable wording can only be judged by a person.
- **SC-008**: An administrator can invite a member, assign them to a team, and later revoke
  their access in under 3 minutes in total without assistance. This is a release acceptance
  check ([quickstart](quickstart.md) §7.3): only an administrator new to the UI can show that it
  needs no assistance.
- **SC-009**: Every interface consumed by the Client, Staff Manager, Staff SDK or Management Web
  UI is covered by a committed contract (shared contracts published in `src/shared/platform-api`)
  and a passing contract test.
- **SC-010**: When two Managers claim the same job concurrently, exactly one claim succeeds in
  100% of tested attempts.

## Assumptions

- **Authentication**: Members sign in with Platform-managed accounts created by email
  invitation; integration with external identity providers is out of scope for this
  specification. Staff Managers authenticate with a credential issued when an administrator
  registers them.
- **Analysis pipeline**: An analysis consists of one detection job followed by one render job,
  matching the two Staff Containers in the architecture. Additional job types are out of scope.
- **Planning scale**: One stamp serves one club with up to about 50 teams, 500 members, and 10
  concurrently active Staff Managers. These are planning baselines, not tested limits.
- **Notification triggers**: Email triggers are defined in FR-038a; no other event sends email.
- **Infrastructure support claims**: No Compose host operating system, CPU architecture or
  hardware combination is claimed as supported. Per constitution Principle IV, each release
  publishes only the combinations it has actually tested.
- **Media limits**: Concrete limits on upload size, duration and accepted formats are set in
  planning and stated to the coach when an upload is rejected.
- **Transport security**: Operators supply TLS for the stamp's public endpoint; how TLS is
  terminated is decided in planning.
- **Backups**: Backup and restore of the database and object store are operator
  responsibilities and are not specified here.
- **Dependencies**: The source layout from
  [Source Layout by Building Block](../20261221-190308-src-building-blocks/spec.md) is in place
  before implementation begins.
