# Deploy a Platform stamp

A stamp is one Docker Compose project serving one club. The images run Linux; no host operating
system, CPU architecture, or GPU configuration is claimed as supported.

| Service | Role | Exposure |
|---|---|---|
| `platform` | REST APIs and Management Web UI | HTTPS on host port `443` by default |
| `init` | Supervises a separate one-shot `initialize` for each Platform startup | None |
| `postgres` | Club data and workflow state | Internal network only |
| `rustfs` | Private media and artifacts | Internal network only |

## From a clean host to ready

1. Install Docker Engine and the Compose v2 plugin. Verify `docker info` and `docker compose version`.
   Arrange DNS and a trusted certificate for the stamp's public HTTPS origin (or choose the
   [Caddy override](#https-overrides)). Have the external SMTP relay's settings available.
2. Obtain a Platform image. Either set `HERBERGER_PLATFORM_IMAGE` to the intended release image
   and pull it, or build from the repository root:

   ```sh
   docker build -f src/platform/src/Herberger.Platform.Api/Dockerfile -t herberger-platform:latest .
   ```

3. In `src/platform/deploy/workload`, copy `operator.env.example` to `operator.env` and replace the
   example values. Set the club name and first administrator's email on a fresh stamp.
   `HERBERGER_PUBLIC_BASE_URL` must be an HTTPS origin with no credentials, path prefix, query,
   or fragment. A port and one trailing slash are allowed.
4. Create the required [secret files](#secrets). For direct TLS use a PKCS#12 certificate containing
   the private key and chain for the public hostname. Create `smtp_password` only when the relay
   requires authentication.
5. Start the stamp. Always specify override files in order: **base**, **one proxy override if
   needed**, then **SMTP authentication if needed**. For direct HTTPS with an authenticated relay:

   ```sh
   docker compose --env-file operator.env -f compose.yaml -f compose.smtp-auth.yaml up -d --no-build --wait
   docker compose --env-file operator.env -f compose.yaml -f compose.smtp-auth.yaml ps -a
   curl --fail-with-body https://club.example.org/health/ready
   ```

   Use the same flags for status and logs. For a relay without authentication, leave
   `HERBERGER_SMTP_USERNAME` blank and omit `-f compose.smtp-auth.yaml`.
6. Expect `{"status":"ready"}` and a healthy `platform`. The first administrator receives an
   invitation. `init` stays running to supervise restarts; its logs show the one-shot child
   process exit. PostgreSQL and RustFS must be healthy before the Platform starts, and each
   Platform start requires a fresh successful initialization before serving ordinary requests.

If readiness is not established, inspect `/health/ready` and the Compose logs for `init` and
`platform`. Failed initialization names `configuration`, `migrations`, `object-store`, or `club`;
the public readiness response identifies the failing check without exposing secrets. After
fixing a transient dependency problem, restart `init` to retry. Use `up -d` with the same files
after changing configuration, and recreate any service whose mounted secret was replaced.
Retrying initialization does not create duplicate clubs, administrators, or invitations.

## HTTPS overrides

- **Automatic HTTPS via Caddy**: add `-f compose.caddy.yaml`. Set `HERBERGER_PUBLIC_HOST`.
  Make its DNS resolve to the Docker host and allow inbound TCP 443 for TLS-ALPN validation.
  Caddy publishes HTTPS and forwards to `platform:8080`; `platform` publishes no host port.
  If the default Caddy subnet conflicts, set both `HERBERGER_CADDY_SUBNET` and a
  `HERBERGER_CADDY_PEER` address in that subnet. Optional `caddy-routes/*.caddy` files are loaded
  before the Platform route; Azure previews use this for their mail catcher.
- **Operator reverse proxy**: add `-f compose.reverse-proxy.yaml`. Point the proxy at the
  published HTTP listener (default `127.0.0.1:8080`) and keep it reachable only by the proxy.
  Set `HERBERGER_REVERSE_PROXY_TRUSTED_PEER` to the single immediate peer IP as seen by the
  Platform, not to a client IP. Configure the proxy to set `X-Forwarded-Proto: https`.
  Use the public HTTPS origin for clients and email links.

Both modes omit TLS secrets from the stamp. Their internal readiness checks use HTTP; ordinary
traffic without an effective HTTPS scheme is rejected.

## Secrets

Each secret is a separate file in `./secrets`, mounted under `/run/secrets`. Never set secret
values in `operator.env` or commit them. Keep the host directory private (for example, mode `0700`
on Linux) and ensure mounted files are readable by the non-root container users. On startup the
Platform names missing or unreadable required files without including their values.

| File | Used by | Content |
|---|---|---|
| `postgres_password` | `postgres`, `init`, `platform` | PostgreSQL password |
| `s3_access_key`, `s3_secret_key` | `rustfs`, `init`, `platform` | Object-store credentials |
| `smtp_password` | `init`, `platform` | SMTP password; required for a nonblank username and only mounted by `compose.smtp-auth.yaml` |
| `tls_certificate` | `platform` | PKCS#12 archive for direct HTTPS |
| `tls_certificate_password` | `platform` | Password of the PKCS#12 archive |

## Configuration

Set nonsecret values in `operator.env`:

| Operator setting | Platform setting | Requirement or default |
|---|---|---|
| `HERBERGER_CLUB_NAME` | `Herberger__Club__Name` | Required on first initialization |
| `HERBERGER_FIRST_ADMINISTRATOR_EMAIL` | `Herberger__Club__FirstAdministratorEmail` | Required on first initialization |
| `HERBERGER_PUBLIC_BASE_URL` | `Herberger__PublicBaseUrl` | Required HTTPS origin for email links and Staff job claims |
| `HERBERGER_DATABASE_HOST`, `_PORT`, `_NAME`, `_USERNAME` | `Herberger__Database__Host`, `__Port`, `__Name`, `__UserName` | `postgres`, `5432`, `herberger`, `herberger` |
| `HERBERGER_OBJECT_STORE_ENDPOINT`, `_BUCKET`, `_REGION` | `Herberger__ObjectStore__Endpoint`, `__Bucket`, `__Region` | `http://rustfs:9000`, `herberger-media`, `us-east-1` |
| `HERBERGER_SMTP_HOST`, `_PORT`, `_USERNAME`, `_FROM`, `_USE_STARTTLS` | `Herberger__Smtp__Host`, `__Port`, `__UserName`, `__From`, `__UseStartTls` | Host and From required; port `587`, blank username, STARTTLS `true` |
| `HERBERGER_MEDIA_MAX_SIZE_BYTES`, `_MAX_DURATION_SECONDS`, `_MAX_WIDTH`, `_MAX_HEIGHT` | `Herberger__Media__MaxSizeBytes`, `__MaxDurationSeconds`, `__MaxWidth`, `__MaxHeight` | `21474836480`, `14400`, `3840`, `2160` |
| `HERBERGER_DETECTION_CPU_CORES`, `_MEMORY_MIB`, `_REQUIRES_GPU` | `Herberger__Jobs__Detection__CpuCores`, `__MemoryMib`, `__RequiresGpu` | `4`, `8192`, `false` |
| `HERBERGER_RENDER_CPU_CORES`, `_MEMORY_MIB`, `_REQUIRES_GPU` | `Herberger__Jobs__Render__CpuCores`, `__MemoryMib`, `__RequiresGpu` | `2`, `4096`, `false` |
| `HERBERGER_REVERSE_PROXY_TRUSTED_PEER` | `Herberger__ReverseProxy__TrustedPeer` | Required with operator proxy; both overrides set `Herberger__ReverseProxy__Trusted` |
| `OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_EXPORTER_OTLP_PROTOCOL` | Same | Optional collector for logs, metrics, and traces; defaults to no export and structured JSON logs on stdout |
| `HERBERGER_HTTPS_PORT`, `HERBERGER_PROXY_BIND`, `HERBERGER_HTTP_PORT` | Compose only | `443`, `127.0.0.1`, `8080` |
| `HERBERGER_STAMP`, `HERBERGER_PLATFORM_IMAGE`, `HERBERGER_RUSTFS_IMAGE`, `HERBERGER_CADDY_IMAGE` | Compose only | Optional stamp name and image references |
| `HERBERGER_PUBLIC_HOST`, `HERBERGER_CADDY_SUBNET`, `HERBERGER_CADDY_PEER` | Caddy override | Host required; subnet and Caddy peer default to `172.30.193.0/24` and `172.30.193.2` |

Back to [Platform deployment](../README.md) or [Azure provisioning](../infrastructure/README.md).
See the [operations contract](../../../../specs/20261221-210832-herberger-platform/contracts/operations.md)
for readiness diagnostics.
