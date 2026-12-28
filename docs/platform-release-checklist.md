# Platform release checklist

Every Platform release publishes exactly what it tested, and claims nothing else
(constitution Principle IV, FR-045). Copy this checklist into the release notes and fill it in.
A combination that isn't listed with a passing result under **Tested combinations** is not
qualified by that release, however similar it is to one that is.

## Before the release

- [ ] The quality gates and automated suites in the feature's `quickstart.md` (§1–2) pass on the
      release commit.
- [ ] The Compose stamp smoke test (`quickstart.md` §5) passes on every combination listed
      below, starting from an empty stamp and from the previous release's stamp.
- [ ] Restart recovery (`quickstart.md` §4) was checked on at least one listed combination.
- [ ] The performance checks (`quickstart.md` §6) ran on at least one listed combination; the
      measured numbers and the hardware are recorded below.
- [ ] The Management Web UI was reviewed against [UX conventions](ux-conventions.md) and
      WCAG 2.2 AA.
- [ ] The release notes, READMEs and operator documentation describe only what this release
      built and tested. No document calls an untested combination "supported".

## Tested combinations

List one row per combination you actually ran. Record exact versions or image digests and link
to the results for that row. Leave out anything you didn't run.

| Host OS and version | CPU architecture | Container engine and version | Compose version | Platform image digest | Object store version or digest | SMTP relay and mode | TLS mode | Result and evidence |
|---------------------|------------------|------------------------------|-----------------|-----------------------|--------------------------------|---------------------|----------|---------------------|
| | | | | | | | | |

## Measured performance

| Combination (row above) | Hardware | Management actions and HTTP reads p95 | Slowest range first byte | Playback and slowest seek | Platform cgroup memory peak |
|-------------------------|----------|---------------------------------------|--------------------------|---------------------------|-----------------------------|
| | | | | | |

These are measurements on the listed hardware, not guarantees for other hardware.

## Not qualified by this release

State each of these explicitly in the release notes. They are qualified separately, never
implied by another result:

- **GPU access**: the Platform doesn't use a GPU, and a Platform release doesn't qualify any
  GPU, driver or GPU passthrough for Staff.
- **Workload compatibility**: a Platform release doesn't qualify Staff Managers, Detector or
  Render Containers, or the desktop Client on any combination. They are qualified in their own
  releases.
- **Unattended Docker availability**: a passing smoke test doesn't establish that the container
  engine restarts the stamp unattended after a host reboot or an engine update, unless that
  was tested and is listed above.
- **Headless operation** doesn't establish any of the above.
- **Replacement object stores**: the Platform uses a replaceable S3-compatible store. Only the
  stores listed under **Tested combinations** were tested; RustFS is the default, not a claim
  about the others.

Record separate evidence and a result (or **not qualified**) for GPU access, workload
compatibility, and unattended Docker availability. One result never substitutes for another.

## At club deployment

Record the [SC-005 deployment acceptance check](../specs/20261221-210832-herberger-platform/quickstart.md#8-deployment-acceptance-check)
for the deployed stamp. On the club network and playback device, a coach plays an accepted
video in the Client and seeks to three positions. Record the release, date, club, network,
device, playback start, each seek start, and pass/fail in the deployment record. Playback and
each seek must show a moving picture within two seconds of the request. The CI Compose
measurement is release evidence, not a substitute for the club's measurement.
