# Contract: Operations (Compose stamp)

**Consumer**: the operator who deploys a club stamp. **Owner**: the Platform. The definitions
live in `src/platform/deploy/workload` (research R8, R9). This contract makes no claim about supported
host operating systems, CPU architectures or hardware (Principle IV; FR-045).

## Services

| Service | Image | Role | Exposed |
|---|---|---|---|
| `platform` | Herberger Platform (Linux) | Serves the API and the Management Web UI | Direct HTTPS (host port defaults to `443`), or behind a trusted TLS-terminating proxy |
| `init` | The same image | Runs a separate one-shot `initialize` process for each Platform start | Nothing |
| `postgres` | PostgreSQL | Club data and workflow state | Internal network only |
| `rustfs` | RustFS | Private media and artifacts | Internal network only |

- `platform` starts after PostgreSQL and RustFS are healthy. `init` watches for each new Platform
  startup, including Docker's automatic restarts. The listener can diagnose failures before serving
  ordinary requests; a prior startup's initialization result cannot make the Platform ready.
- After each `initialize` process exits, `init` writes the startup marker (see
  [data model: Startup Marker](../data-model.md#startup-marker)) to a volume shared only with
  `platform`, which reads it for readiness. The volume holds no club data and needs no backup.
- No other service exists: no UI container, workflow server, broker or cache.
- **Direct HTTPS (default)**: the Compose stamp publishes the Platform's TLS listener.
  Kestrel terminates TLS with the operator-supplied certificate. API and Management Web UI
  callers use HTTPS.
- **Automatic HTTPS (optional)**: the `compose.caddy.yaml` override adds a `caddy` service that
  obtains Let's Encrypt certificates for `HERBERGER_PUBLIC_HOST`, terminates caller-facing
  TLS, and forwards over HTTP to `platform:8080`. `platform` then publishes no port and
  needs no TLS secrets (research R9).
- **Operator reverse proxy (alternative)**: `compose.reverse-proxy.yaml` lets the operator's
  proxy terminate caller-facing TLS and forward over HTTP to the Platform listener, which
  must be reachable only by the proxy. Both proxy overrides accept forwarded headers only
  from the configured immediate proxy IP; ordinary requests without an effective HTTPS
  scheme are rejected.
- **Internal probes**: `/health/live` and `/health/ready` can use HTTP on the proxy-mode
  listener. The Compose readiness check uses HTTP in proxy mode and HTTPS in direct mode.

## Secrets

Secrets are files mounted under `/run/secrets`. They are never committed and never set as
environment variables.

| Secret | Used by |
|---|---|
| `postgres_password` | `postgres`, `init`, `platform` |
| `s3_access_key`, `s3_secret_key` | `rustfs`, `init`, `platform` |
| `smtp_password` | `platform` (required with a nonblank SMTP username; mounted only by `compose.smtp-auth.yaml`) |
| `tls_certificate`, `tls_certificate_password` | `platform` (omitted in trusted reverse-proxy mode) |

When a required secret is missing, the one-shot command or `platform` exits with a non-zero code. The message
names the secret but never shows its value (User Story 1, scenario 3).

## Configuration (environment)

| Setting | Required | Meaning |
|---|---|---|
| `Herberger__Club__Name` | Yes, on first initialization | The club's display name |
| `Herberger__Club__FirstAdministratorEmail` | Yes, on first initialization | Receives the first invitation |
| `Herberger__PublicBaseUrl` | Yes | HTTPS origin, used in invitation, recovery, and job-failure links and as `platformBaseUrl` in Staff job claims |
| `Herberger__Database__Host`, `__Port`, `__Name`, `__UserName` | No (defaults `postgres`, `5432`, `herberger`, `herberger`) | Where PostgreSQL is; the password comes from the `postgres_password` secret |
| `Herberger__ObjectStore__Endpoint`, `__Bucket`, `__Region` | Endpoint: yes (for example `http://rustfs:9000`) | Where the private object store is; the keys come from the `s3_access_key` and `s3_secret_key` secrets |
| `Herberger__Smtp__Host`, `__Port`, `__UserName`, `__From`, `__UseStartTls` | Host and From: yes | The external relay. An omitted, empty, or whitespace-only username disables authentication. With a nonblank username, supply a readable `smtp_password` secret and include `compose.smtp-auth.yaml` after the base file and any proxy override. |
| `Herberger__Media__MaxSizeBytes`, `__MaxDurationSeconds`, `__MaxWidth`, `__MaxHeight` | No | Media limits (research R10) |
| `Herberger__Jobs__Detection__CpuCores`, `__MemoryMib`, `__RequiresGpu`; the same under `Herberger__Jobs__Render__` | No (detection `4`, `8192`, `false`; render `2`, `4096`, `false`) | The resource needs declared on new jobs, which Staff Managers match against their machine (FR-028a). No GPU setup is qualified as supported, so no job requires one by default. |
| `Herberger__ReverseProxy__Trusted` | No | Accept forwarded headers from the operator's proxy |
| `Herberger__ReverseProxy__TrustedPeer` | In trusted reverse-proxy mode | The single immediate proxy IP address as seen by the Platform; only this peer's forwarded headers are accepted |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | No | Exports OpenTelemetry logs, metrics and traces over OTLP to the operator's collector. Without it, the Platform and the one-shot commands write structured JSON logs to standard output only, readable with `docker compose logs` (research R13). |

The Management UI and Platform APIs must be served from the root of the public origin, even behind
a proxy. A port and a single trailing slash are allowed; path prefixes, credentials, queries, and
fragments are not. Initialization and startup reject a missing or invalid public base URL, naming
the setting without printing its value.

## `initialize` command

1. Validate the configuration and secrets.
2. Apply pending migrations in order. Every migration runs in a transaction, and a failure
   stops initialization.
3. Ensure the media bucket exists and denies public access.
4. On first initialization only, create the club and queue the first administrator's
   invitation.
5. Exit with `0`.

Running it again on a stamp that is already up to date changes nothing and exits `0`
(FR-036). Every failure exits non-zero and names the step that failed (User Story 1,
scenario 2).

## Readiness

| `/health/ready` status | `check` | Meaning |
|---|---|---|
| `initializing` | `migrations` or `bootstrap` | The schema has not been confirmed or bootstrap has not finished. |
| `initialization-failed` | Failed step | The schema does not match, or a bootstrap step failed. A successful retry clears it. |
| `dependency-unavailable` | `bootstrap` | The current startup marker could not be read. Ordinary requests stay gated, even if they were previously served. |
| `dependency-unavailable` | `postgres` or `object-store` | The PostgreSQL or object-store probe failed. Until readiness has been established, ordinary requests stay gated. Once the gate has opened, affected operations get `503 dependency-unavailable` with a retryable problem. |
| `ready` | Omitted | Serving normally. |

The probe returns JSON status, not a problem document. Ordinary requests rejected by the gate
receive `503 not-ready` with `Retry-After`, regardless of the probe's failure status or check.
For `HEAD`, the response has the same status and retry header but no body.

## Local development (not a deployment)

`Herberger.Platform.AppHost` starts PostgreSQL, RustFS, the `initialize` step, the Platform
and the Vite development server for the Management Web UI with one command. Staff components
are not started (FR-040). API callers and browsers use HTTPS. Vite also forwards Management
API calls to the Platform's HTTPS endpoint. Aspire checks `/health/ready` over the Platform's
internal HTTP endpoint; the HTTP listener does not serve API or UI traffic.
