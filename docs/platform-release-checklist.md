# Platform release checklist

Every Platform release publishes the exact combinations it tested and claims nothing else
(constitution Principle IV, FR-045). Copy this checklist into the release notes and fill it in.
List failed combinations as failed; neither those nor untested combinations qualify as supported.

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
- [ ] The release acceptance checks below have recorded results. A club-network result applies
      only to the club and playback setup tested.
- [ ] The release notes, READMEs and operator documentation describe only what this release
      built and tested. No document calls an untested combination "supported".

## Tested combinations

List one row per combination you actually ran. Leave out anything you didn't run.

| Host OS and version | CPU architecture | Container engine and version | Compose version | Object store and version | SMTP relay and TLS mode | Platform image digest | Result |
|---------------------|------------------|------------------------------|-----------------|--------------------------|-------------------------|-----------------------|--------|
| | | | | | | | |

## Measured performance

| Combination (row above) | Hardware | Management actions p95 | Network profile | Slowest range first byte | Slowest playback start | Slowest seek start | Platform memory peak |
|-------------------------|----------|------------------------|-----------------|--------------------------|------------------------|--------------------|----------------------|
| | | | | | | | |

These are measurements on the listed hardware, not guarantees for other hardware.

## Release acceptance

Record these checks at the Release level, not as merge gates. See the
[Platform quickstart](../specs/20261221-210832-herberger-platform/quickstart.md#7-release-acceptance-checks)
for the procedures.

### Operator time to readiness (SC-002)

An operator follows the deployment runbook without help on a clean setup. Pass when the stamp
reports ready in under 30 minutes.

| Date | Checked by | Machine and Docker version | Time to ready | Result |
|------|------------|----------------------------|---------------|--------|
| | | | | |

### Assistive-technology review (SC-007)

Review every UI page with a screen reader, including focus order, labels and error text. Record
findings; pass when no WCAG 2.2 AA failure remains.

| Date | Checked by | Browser and assistive technology | Findings | Result |
|------|------------|----------------------------------|----------|--------|
| | | | | |

### Unassisted member management (SC-008)

A first-time administrator invites a member, assigns them to an existing team and later
revokes access. Pass when the combined active time is under three minutes without help.

| Date | Checked by | Administrator | Combined active time | Result |
|------|------------|---------------|----------------------|--------|
| | | | | |

### Media latency on the club network (SC-005)

On the club network, a coach starts playback in the Client and seeks to three different
positions. Pass when playback and every seek begin within two seconds.

| Date | Club | Network and playback device | Slowest start | Result |
|------|------|-----------------------------|---------------|--------|
| | | | | |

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
