# Herberger — Fundamental Architecture

> **Status:** This self-contained document summarizes the intended architecture;
> it does not claim that the production system has been implemented or that
> every target has been qualified for support.

## Fundamental goal

Herberger helps soccer clubs organize their coaching work around teams, matches
and video. Coaches use a dedicated desktop Client to prepare matches, review
video and analysis, and present findings to their teams. Club administrators
use a separate Web UI to manage the club. The Platform is the central authority
for club data, access, media and analysis workflows; trusted contributors can
provide compute through a Staff Manager, which runs purpose-specific
Containers for video analysis and overlay rendering.

The separation is intentional: the Client is the coach's workplace, the
Platform owns application state and coordinates work, and Staff Containers do
the assigned processing. The Staff Manager supervises Containers; it does not
perform their video-processing work.

## Fundamental architecture

The SVG image below is stored alongside this document so Markdown renderers can display it reliably.

![Herberger fundamental architecture diagram](./Herberger-Fundamental-Architecture.svg)

### Runtime operating systems

These are the initial architecture support targets, not a claim that the
products or every combination have been implemented and qualified. Releases
must publish their exact tested combinations.

| Component | Initial runtime targets |
| --- | --- |
| Client | **Windows:** Windows 11 under standard servicing, x64. **Linux:** latest two Ubuntu LTS releases with Ubuntu Desktop, x64. **macOS:** latest two stable major releases, x64 or ARM64 only where supported by that OS release. |
| Staff Manager | **Windows:** Windows 11 under standard servicing, x64. **Linux:** latest two Ubuntu LTS releases, x64; tray mode on Ubuntu Desktop, headless mode also on Ubuntu Server. **macOS:** latest two stable major releases, x64 or ARM64 only where supported by that OS release. |
| Staff Containers | Linux Staff Containers. On Windows and macOS, Docker Desktop runs them in a Linux VM; on Linux, Docker Engine runs them natively. Initial CPU architecture mapping: Windows x64 → Linux amd64; Linux x64 → Linux amd64; macOS x64 → Linux amd64; macOS ARM64 → Linux arm64. |
| Platform stamp services | Docker Compose containers. The Platform image is Linux-based; the architecture does not define a supported Compose host-OS matrix here. |
| Management Web UI | Runs in the user's browser and is served by the Platform container in production. It is not a separate production service/container. |

Headless operation does not establish unattended Docker availability on
Windows or macOS. GPU access and workload compatibility require separate
qualification.

### Selected implementation details

- **Platform:** C# / ASP.NET Core on .NET LTS; .NET Aspire for development
  composition; Docker and Docker Compose for deployment. Workflow Core is
  embedded in the Platform, not a separate service.
- **Platform data and media:** PostgreSQL stores application metadata and
  durable workflow state. RustFS is the default S3-compatible object store.
  The Platform uses Dapper with CQRS-style commands and queries, FluentMigrator
  for application migrations, YARP for authenticated media reads, and the AWS
  SDK for .NET (`AWSSDK.S3`) for S3 access.
- **Platform media preparation:** `ffprobe` and FFmpeg are supervised from
  .NET. This is distinct from Client-side camera normalization.
- **Platform Web UI:** React, TypeScript and Vite produce a browser SPA served
  by the Platform in production.
- **Client:** Electron with React, TypeScript and Vite. Its camera-normalization
  encoder implementation has not been selected.
- **Staff Manager:** C# / .NET LTS shared core with Avalonia for tray UI;
  headless mode does not start Avalonia. The Manager uses the Docker Engine API
  through a .NET client library rather than Docker CLI subprocesses.
- **Staff Containers and SDK:** Linux Containers use a Python Staff SDK with
  a synchronous public API and HTTPX synchronous transport. Python packaging
  uses `uv`, a committed `uv.lock`, and `uv_build` for the SDK wheel.
  Detector/model and Render/framework implementations are not selected here.
- **Email:** the Platform uses MailKit for SMTP and Fluid for shipped Liquid
  templates. SMTP is supplied by an operator-configured relay; an
  allowlist-based HTML sanitizer library has not yet been selected.

The architecture is not yet implemented. Selected technologies are not
qualification claims, and unselected implementation details remain open.
