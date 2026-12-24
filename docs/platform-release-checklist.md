# Platform release checklist

Every Platform release publishes exactly what it tested, and claims nothing else
(constitution Principle IV, FR-045). Copy the result tables into the release notes and link the
test evidence. A successful run qualifies only the combination and scenarios recorded for it.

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

List one row per combination you actually ran. Leave out anything you didn't run.

| Host OS and version | CPU architecture | Container engine and version | Compose version | Platform, PostgreSQL and object-store image versions | SMTP relay and version | TLS mode | Test evidence and result |
|---------------------|------------------|------------------------------|-----------------|------------------------------------------------------|------------------------|----------|--------------------------|
| | | | | | | | |

## Measured performance

| Combination (row above) | Hardware | Management reads p95 | Range read first byte max | Platform memory peak |
|-------------------------|----------|------------------------|---------------------------|----------------------|
| | | | | |

These are measurements on the listed hardware, not guarantees for other hardware.

## Separate qualifications

For each area, publish its tested combination, scenario, and evidence, or state **not qualified**.
None can be inferred from headless operation or from another qualification.

- **GPU access**: the Platform doesn't use a GPU, and a Platform release doesn't qualify any
  GPU, driver or GPU passthrough for Staff.
- **Workload compatibility**: a Platform release doesn't qualify Staff Managers, Detector or
  Render Containers, or the desktop Client on any combination. They are qualified in their own
  releases.
- **Unattended Docker availability**: report separately whether the engine starts without an
  interactive login and whether the stamp recovers after a host reboot or engine update. A passing
  smoke test does not establish either.
- **Replacement object stores**: the Platform uses a replaceable S3-compatible store. Only the
  stores listed under **Tested combinations** were tested; RustFS is the default, not a claim
  about the others.
