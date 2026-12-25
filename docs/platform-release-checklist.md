# Platform release checklist

Every Platform release publishes exactly what it tested, and claims nothing else
(constitution Principle IV, FR-045). Copy this checklist into the release notes and fill it in.
A combination that isn't listed under **Tested combinations** is not supported by that release,
however similar it is to one that is.

## Before the release

- [ ] The quality gates and automated suites in the Platform [quickstart](../specs/20261221-210832-herberger-platform/quickstart.md) (§1–2) pass on the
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

| Host OS and version | CPU architecture | Container engine and version | Compose version | Object store and version | SMTP relay and version | TLS mode | Result and evidence |
|---------------------|------------------|------------------------------|-----------------|--------------------------|------------------------|----------|---------------------|
| | | | | | | | |

## Measured performance

| Combination (row above) | Hardware | Management actions p95 | Range read first byte p95 | Platform memory peak |
|-------------------------|----------|------------------------|---------------------------|----------------------|
| | | | | |

These are measurements on the listed hardware, not guarantees for other hardware.

## Separate qualification

Record a result and evidence for each of these on each listed combination, or state **not
qualified**. Headless operation or a successful Compose smoke test is not evidence for any
of them.

| Capability | Evidence required for a qualification claim |
|------------|---------------------------------------------|
| GPU access | GPU, driver and runtime passthrough verified. The Platform does not use a GPU; a Platform release does not qualify GPU access for Staff. |
| Workload compatibility | Name the workload and version and link its compatibility results. Platform testing does not qualify the desktop Client, Staff Managers, Detector or Render Containers. |
| Unattended Docker availability | Show that Docker and the stamp started after host reboot without a login or manual intervention. List engine updates separately if tested. |

Only the object stores listed under **Tested combinations** were tested. RustFS is the default,
not a claim about other S3-compatible stores.
