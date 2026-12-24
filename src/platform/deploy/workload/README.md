# Platform workload

The Docker Compose stamp: what runs on a stamp's host. A stamp is one Docker Compose project
that serves exactly one club. It runs four services, plus the optional Caddy container described
under [automatic HTTPS](#with-automatic-https-caddy):

| Service | Role | Exposed |
|---|---|---|
| `platform` | Serves the REST APIs and the Management Web UI | HTTPS host port (default `443`, container port `8443`) |
| `init` | The same image, run once with `initialize`: migrations, private bucket, first administrator | Nothing; exits |
| `postgres` | Club data and workflow state | Internal network only |
| `rustfs` | Private media and artifacts (S3-compatible) | Internal network only |

`platform` starts only after `init` completed successfully and `postgres` and `rustfs` are
healthy. Until initialization has succeeded, `/health/ready` reports a non-ready status and
every other request gets `503 not-ready`.

No host operating system, CPU architecture or hardware is claimed as supported. The images are
Linux images; whether a given host runs them is for the operator to verify.

## Deploy a stamp

1. Make sure `docker info` and `docker compose version` succeed. Build the Platform image from
   the repository root, or use a prebuilt image:

   ```sh
   docker build -f src/platform/src/Herberger.Platform.Api/Dockerfile -t herberger-platform:latest .
   ```

2. In `src/platform/deploy/workload`, copy `operator.env.example` to `operator.env`. Replace the
   sample club, public HTTPS address, administrator and relay settings. For a prebuilt image, set
   `HERBERGER_PLATFORM_IMAGE` to its tag and make sure Docker can pull it.
3. Prepare the DNS name and TLS certificate (or choose one of the proxy options below). Create
   `./secrets` with access restricted to the operator; supply the files in the [secrets table](#secrets).
   Compose mounts the files, so they also need to be readable by the corresponding container user.
4. Start the stamp:

   ```sh
   docker compose --env-file operator.env up -d --wait --wait-timeout 180
   ```

5. From a machine that can reach the public HTTPS address, substitute your `HERBERGER_PUBLIC_BASE_URL`:

   ```sh
   curl --fail --show-error https://club.example.org/health/ready
   ```

   The response should be `{"status":"ready"}`. If it is not, run
   `docker compose --env-file operator.env ps -a` and
   `docker compose --env-file operator.env logs init platform` (with the same override, if used).
   When ready, the first administrator receives an invitation email through the configured relay.

Running `init` again (`docker compose --env-file operator.env run --rm init`) on an
up-to-date stamp changes nothing and exits `0`. When it fails, it exits non-zero and its log
names the step that failed: `configuration`, `migrations`, `object-store` or `club`.

### Behind your own reverse proxy

When a proxy you operate terminates TLS, add the override file. The Platform then listens on
plain HTTP on the private backend port (default `127.0.0.1:8080`), trusts forwarded headers,
and needs no TLS secrets. Keep this backend private and have the proxy overwrite the forwarded
headers, including `X-Forwarded-Proto: https`:

```sh
docker compose -f compose.yaml -f compose.reverse-proxy.yaml --env-file operator.env up -d
```

### With automatic HTTPS (Caddy)

To let the stamp obtain and renew a Let's Encrypt certificate itself, use `compose.caddy.yaml`
instead of the reverse-proxy override. It adds a [Caddy](https://caddyserver.com) container that
terminates TLS for `HERBERGER_PUBLIC_HOST` with the [Caddyfile](Caddyfile) and forwards to the
Platform. The Platform runs in trusted reverse-proxy mode, publishes no port of its own and needs
no TLS secrets. The host name must resolve to this host and public port 443 must reach Caddy
for the TLS-ALPN certificate challenge:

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
| `smtp_password` | `platform` | The relay password; for a relay without authentication, omit the username and mount an empty file |
| `tls_certificate` | `platform` | The PKCS#12 (`.pfx`) certificate for the public host name; not used behind a proxy or with Caddy |
| `tls_certificate_password` | `platform` | The certificate password; not used behind a proxy or with Caddy |

## Configuration

`operator.env` sets these values; `compose.yaml` passes them to the Platform.

| Setting | Platform setting | Required | Meaning |
|---|---|---|---|
| `HERBERGER_CLUB_NAME` | `Herberger__Club__Name` | Yes, on first initialization | The club's display name |
| `HERBERGER_FIRST_ADMINISTRATOR_EMAIL` | `Herberger__Club__FirstAdministratorEmail` | Yes, on first initialization | Receives the first invitation |
| `HERBERGER_PUBLIC_BASE_URL` | `Herberger__PublicBaseUrl` | Yes | Used in email links |
| `HERBERGER_SMTP_HOST`, `_PORT`, `_USERNAME`, `_FROM`, `_USE_STARTTLS` | `Herberger__Smtp__*` | Host and From: yes | The external relay |
| — | `Herberger__Database__Host`, `__Port`, `__Name`, `__UserName` | Set by Compose | The stamp's PostgreSQL service (`postgres`, `5432`, `herberger`, `herberger`) |
| — | `Herberger__ObjectStore__Endpoint` | Set by Compose | The stamp's RustFS service (`http://rustfs:9000`) |
| `HERBERGER_OBJECT_STORE_BUCKET` | `Herberger__ObjectStore__Bucket` | No | The private media bucket (default `herberger-media`) |
| — | `Herberger__ObjectStore__Region` | No | S3 signing region (default `us-east-1`) |
| — | `Herberger__Media__MaxSizeBytes`, `__MaxDurationSeconds`, `__MaxWidth`, `__MaxHeight` | No | Upload and media inspection limits |
| — | `Herberger__Jobs__Detection__CpuCores`, `__MemoryMib`, `__RequiresGpu` and their `Herberger__Jobs__Render__` equivalents | No | Staff job requirements (detection defaults to `4`, `8192`, `false`; rendering to `2`, `4096`, `false`) |
| Proxy overrides | `Herberger__ReverseProxy__Trusted` | No | Trust the forwarding proxy instead of using Kestrel TLS |
| `HERBERGER_HTTPS_PORT` | | No (default `443`) | The host port for HTTPS |
| `HERBERGER_PUBLIC_HOST` | | With Caddy | The host name Caddy serves and gets the certificate for |
| `HERBERGER_PROXY_BIND`, `HERBERGER_HTTP_PORT` | | No | Private host binding and port for an operator-supplied proxy |
| `HERBERGER_PLATFORM_IMAGE`, `HERBERGER_RUSTFS_IMAGE`, `HERBERGER_CADDY_IMAGE` | | No | Image references |

To set optional Platform settings without an `operator.env` variable, use a Compose override
to add them to the `platform` environment. Apply an object-store region override to `init` as
well so both use the same signing region.

The authoritative contract is
[contracts/operations.md](../../../../specs/20261221-210832-herberger-platform/contracts/operations.md).

Back to the [Platform deployment](../README.md).

**Does not belong here**: local development orchestration, which belongs in
[Herberger.Platform.AppHost](../../src/Herberger.Platform.AppHost/README.md), the Azure resources
a stamp runs on, which belong in [infrastructure](../infrastructure/README.md), or secrets, which
are supplied at runtime and never committed.
