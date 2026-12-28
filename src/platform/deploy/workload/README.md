# Platform workload

The Docker Compose stamp: what runs on a stamp's host. A stamp is one Docker Compose project
that serves exactly one club. It runs four services, plus the optional Caddy container described
under [automatic HTTPS](#with-automatic-https-caddy):

| Service | Role | Exposed |
|---|---|---|
| `platform` | Serves the REST APIs and the Management Web UI | HTTPS host port (default `443`, container port `8443`) |
| `init` | The same image supervises a separate one-shot `initialize` for every Platform start | Nothing |
| `postgres` | Club data and workflow state | Internal network only |
| `rustfs` | Private media and artifacts (S3-compatible) | Internal network only |

`platform` starts after PostgreSQL and RustFS are healthy. `init` applies migrations, ensures the
bucket is private, and queues the first administrator's invitation. Until the one-shot process for
the **current** Platform startup succeeds, `/health/ready` reports a non-ready status and ordinary
requests receive `503 not-ready`. A restart cannot reuse the previous result.

No host operating system, CPU architecture or hardware is claimed as supported. The images are
Linux images; whether a given host runs them is for the operator to verify.

## Deploy a stamp

1. Install Docker Engine and the Docker Compose plugin (Compose 2.24.4 or later for overrides).
   Obtain a trusted PKCS#12 certificate for the public HTTPS origin (or choose one proxy mode below),
   and arrange access to an SMTP relay. Clone this repository. From the repository root, build the
   Platform image, or set `HERBERGER_PLATFORM_IMAGE` to an image you already have:

   ```sh
   docker build -f src/platform/src/Herberger.Platform.Api/Dockerfile -t herberger-platform:latest .
   ```

2. In `src/platform/deploy/workload`, copy `operator.env.example` to `operator.env`, replace the
   placeholder values and set `HERBERGER_PUBLIC_BASE_URL` to the public HTTPS origin. Configure DNS
   and allow inbound traffic only to the chosen HTTPS listener.
3. Create `./secrets` with restricted access on the host and supply the applicable files below.
   The mounted files must be readable by the non-root container users. Never commit the folder.
4. Start the stamp. For direct TLS and an unauthenticated SMTP relay:

   ```sh
   docker compose --env-file operator.env -f compose.yaml up -d
   docker compose --env-file operator.env -f compose.yaml logs init platform
   curl --fail --show-error https://club.example.org/health/ready
   ```

5. Use your actual public origin in the probe; it must return HTTP 200 and `{"status":"ready"}`.
   The `init` log shows the current startup's one-shot process exited with code `0`, and the
   first administrator receives an invitation email.

If the probe is not ready, inspect its `check` and the `init` and `platform` logs. Correct the
reported failure, then restart `platform` to run initialization again. Initialization itself
is idempotent; a failed run exits nonzero and names the failed step when known.

Keep the `--env-file` and ordered `-f` options for all commands: **base**, **one proxy override**
if used, then **SMTP authentication** if used. A relay with a blank username does not use an
SMTP password file. With a nonblank username, create `secrets/smtp_password` and pass
`-f compose.smtp-auth.yaml` after the other files.

### Behind your own reverse proxy

When a proxy you operate terminates TLS, add the override file. The Platform then listens on
plain HTTP on the configured host port (default `127.0.0.1:8080`) and needs no TLS secrets.
Set `HERBERGER_PROXY_TRUSTED_PEER` to the immediate proxy IP as seen by the container. Restrict
access to the proxy alone; the Platform ignores forwarded headers from other peers:

```sh
docker compose -f compose.yaml -f compose.reverse-proxy.yaml --env-file operator.env up -d
```

### With automatic HTTPS (Caddy)

To let the stamp obtain and renew a Let's Encrypt certificate itself, use `compose.caddy.yaml`
instead of the reverse-proxy override. It adds a [Caddy](https://caddyserver.com) container that
terminates TLS for `HERBERGER_PUBLIC_HOST` with the [Caddyfile](Caddyfile) and forwards to the
Platform. The Platform runs in trusted reverse-proxy mode, publishes no port of its own and needs
no TLS secrets. The host name must resolve to this host, and port 443 must reach it for
TLS-ALPN-01 certificate issuance:

```sh
docker compose -f compose.yaml -f compose.caddy.yaml --env-file operator.env up -d
```

Route files (`*.caddy`) in `./caddy-routes` are added to the site before the Platform route; the
Azure previews use one to serve their mail catcher.

### On Azure

The Deploy workflow runs stamps on Azure VMs with automatic HTTPS. The VMs come from
[infrastructure](../infrastructure/README.md); on every deployment, `install.sh` installs this
workload on the VM:

| File | Purpose |
|---|---|
| `install.sh` | Generates the stamp's secrets once, downloads and loads the tested Platform image, starts the stamp with `compose.caddy.yaml` and waits until the Platform is ready |
| `compose.preview.yaml` | Previews only: Mailpit catches every email instead of a real relay; Caddy serves its UI at `/mail/` (user `preview`) when the TEST environment secret `PREVIEW_MAIL_PASSWORD` is set |

`postgres_password`, `s3_access_key` and `s3_secret_key` are generated on the VM and never leave
it. A production stamp's SMTP password is the PROD environment secret `SMTP_PASSWORD_<NAME>`
(stamp name in upper case, dashes as underscores).

## Secrets

Each secret is a file in `./secrets`, mounted under `/run/secrets`. Secrets are never
environment variables and are never committed. Trailing newlines are ignored. A missing
required secret stops `init` and `platform` with a message that names the secret but never
shows a value.

| Secret file | Used by | Content |
|---|---|---|
| `postgres_password` | `postgres`, `init`, `platform` | The database password |
| `s3_access_key`, `s3_secret_key` | `rustfs`, `init`, `platform` | The object-store credentials |
| `smtp_password` | `platform` | The relay password; required only for a nonblank username and only mounted by `compose.smtp-auth.yaml` |
| `tls_certificate` | `platform` | The PKCS#12 (`.pfx`) certificate for the public host name; not used behind a proxy or with Caddy |
| `tls_certificate_password` | `platform` | The certificate password; not used behind a proxy or with Caddy |

## Configuration

`operator.env` sets these values; `compose.yaml` passes them to the Platform.

| Setting | Platform setting | Required | Meaning |
|---|---|---|---|
| `HERBERGER_CLUB_NAME` | `Herberger__Club__Name` | Yes, on first initialization | The club's display name |
| `HERBERGER_FIRST_ADMINISTRATOR_EMAIL` | `Herberger__Club__FirstAdministratorEmail` | Yes, on first initialization | Receives the first invitation |
| `HERBERGER_PUBLIC_BASE_URL` | `Herberger__PublicBaseUrl` | Yes | HTTPS origin for email links and Staff job claims; a port and trailing slash are allowed, but not paths, credentials, queries or fragments |
| `HERBERGER_SMTP_HOST`, `_PORT`, `_USERNAME`, `_FROM`, `_USE_STARTTLS` | `Herberger__Smtp__*` | Host and From: yes | The external relay |
| `HERBERGER_OBJECT_STORE_BUCKET` | `Herberger__ObjectStore__Bucket` | No | The private media bucket |
| `HERBERGER_HTTPS_PORT` | | No (default `443`) | The host port for HTTPS |
| `HERBERGER_PUBLIC_HOST` | | With Caddy | The host name Caddy serves and gets the certificate for |
| `HERBERGER_PROXY_TRUSTED_PEER` | `Herberger__ReverseProxy__TrustedPeer` | With your own proxy | The immediate proxy IP as seen by the Platform |
| `HERBERGER_CADDY_SUBNET`, `HERBERGER_CADDY_PEER` | | No | Dedicated address range and immediate peer IP; choose nonoverlapping values for multiple stamps on one host |
| `HERBERGER_PLATFORM_IMAGE`, `HERBERGER_RUSTFS_IMAGE`, `HERBERGER_CADDY_IMAGE` | | No | Image references |

`compose.yaml` fixes the database settings (`Herberger__Database__Host`, `__Port`, `__Name`,
`__UserName`) and the object-store endpoint (`Herberger__ObjectStore__Endpoint`) to the stamp's
own services. `Herberger__ObjectStore__Region` is optional. The media limits
(`Herberger__Media__MaxSizeBytes`, `__MaxDurationSeconds`, `__MaxWidth`, `__MaxHeight`) and job
resource declarations (`Herberger__Jobs__Detection__CpuCores`, `__MemoryMib`, `__RequiresGpu`, and
the same under `Herberger__Jobs__Render__`) are optional Platform settings. Jobs default to
4 CPU cores and 8192 MiB for detection, 2 CPU cores and 4096 MiB for rendering, and no GPU.

The authoritative contract is
[contracts/operations.md](../../../../specs/20261221-210832-herberger-platform/contracts/operations.md).

Back to the [Platform deployment](../README.md).

**Does not belong here**: local development orchestration, which belongs in
[Herberger.Platform.AppHost](../../src/Herberger.Platform.AppHost/README.md), the Azure resources
a stamp runs on, which belong in [infrastructure](../infrastructure/README.md), or secrets, which
are supplied at runtime and never committed.
