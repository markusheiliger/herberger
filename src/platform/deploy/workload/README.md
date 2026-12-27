# Platform workload

The Docker Compose stamp: what runs on a stamp's host. A stamp is one Docker Compose project
that serves exactly one club. It runs four services, plus the optional Caddy container described
under [automatic HTTPS](#with-automatic-https-caddy):

| Service | Role | Exposed |
|---|---|---|
| `platform` | Serves the REST APIs and the Management Web UI | HTTPS host port (default `443`, container port `8443`) |
| `init` | Watches for Platform starts and runs a separate `initialize` process for each: migrations, private bucket, first administrator | Nothing |
| `postgres` | Club data and workflow state | Internal network only |
| `rustfs` | Private media and artifacts (S3-compatible) | Internal network only |

`platform` starts after `postgres` and `rustfs` are healthy. If the Platform is running but
initialization hasn't succeeded for this start, `/health/ready`
reports a non-ready status and non-health requests get `503 not-ready`.

Initialization sets and reads back all four S3 Block Public Access settings on the media
bucket, even if it already exists. This blocks new public ACLs and policies, ignores existing
public ACLs on both the bucket and objects, and restricts public bucket policies. Initialization
also removes any existing bucket policy. If the endpoint or credentials cannot establish these
protections, initialization fails at the `object-store` step and the stamp stays non-ready.
Use a dedicated bucket and an S3 endpoint that supports `PutPublicAccessBlock`,
`GetPublicAccessBlock`, and `DeleteBucketPolicy`. The RustFS integration test checks that
initializing an existing public bucket denies anonymous listing and reads of existing media
without changing the media or club data.

No host operating system, CPU architecture or hardware is claimed as supported. The images are
Linux images; whether a given host runs them is for the operator to verify.

## Deploy a stamp

1. On a clean machine, install Docker Engine and Docker Compose v2 (v2.24.4 or newer for the
   proxy overrides), Git, OpenSSL and curl. Obtain a copy of the repository and an SMTP relay.
   Point your public DNS name at the stamp host and allow incoming TCP on the HTTPS port.

2. From the repository root, build the Platform image, or pull the release image and set
   `HERBERGER_PLATFORM_IMAGE` to its reference:

   ```sh
   docker build -f src/platform/src/Herberger.Platform.Api/Dockerfile -t herberger-platform:latest .
   ```

3. In `src/platform/deploy/workload`, copy `operator.env.example` to `operator.env`.
   Set the public HTTPS URL (including the port if it isn't 443), club name, first
   administrator's email and SMTP settings. Leave the SMTP username empty for a relay that
   doesn't require authentication.
4. Create `secrets` under this folder with mode `0700`. On a **fresh** stamp, generate three
   distinct values and write each directly to its file:

   ```sh
   mkdir -m 700 secrets
   openssl rand -hex 24 > secrets/postgres_password
   openssl rand -hex 10 > secrets/s3_access_key
   openssl rand -hex 20 > secrets/s3_secret_key
   ```

   If the relay authenticates, put its password in `secrets/smtp_password`. Otherwise omit
   that file. For the base stamp, supply a PKCS#12
   certificate matching the public host name in `secrets/tls_certificate` and its password
   in `secrets/tls_certificate_password`. If your certificate and key are PEM files, generate
   a unique password file and convert them:

   ```sh
   openssl rand -hex 24 > secrets/tls_certificate_password
   openssl pkcs12 -export -in /path/to/fullchain.pem -inkey /path/to/private-key.pem \
     -out secrets/tls_certificate -passout file:secrets/tls_certificate_password
   ```

   Keep the directory private, but make the files readable by the containers'
   non-root users (`chmod 644 secrets/*` on a host using Unix file modes). Don't overwrite
   stored data credentials when restarting or updating the stamp.
5. Start the base stamp, or use one of the proxy commands below instead:

   ```sh
   docker compose --env-file operator.env up -d --no-build
   ```

   For authenticated SMTP, include `-f compose.yaml -f compose.smtp-auth.yaml`. If you use
   a proxy mode, put its `-f` option between those two files. Use the same files for subsequent
   Compose commands. Existing authenticated stamps must add this override on update.

6. Check readiness at the public URL you configured:

   ```sh
   docker compose --env-file operator.env ps -a
   curl --fail --show-error https://club.example.org/health/ready
   ```

   The endpoint returns `{"status":"ready"}` and the first administrator receives an
   invitation email. If `init` failed or the Platform stays unhealthy, inspect
   `docker compose --env-file operator.env logs init platform` before retrying.
   Include the same `-f` options in status and log commands when using an override.

Every Platform start, including an automatic Docker restart, requests a fresh one-shot
initialization. On an up-to-date stamp it leaves existing data unchanged. The Platform
stays reachable for diagnostics but does not serve requests on a previous start's result.
The one-shot process exits non-zero on failure and logs the failed step: `configuration`,
`migrations`, `object-store` or `club`. If the process exits before it can record a failed step,
readiness reports `initialization-failed` with check `process-exit`; the init supervisor logs
the exit code. After correcting the cause, retry with
`docker compose --env-file operator.env restart init`.

### Behind your own reverse proxy

When a proxy you operate terminates TLS, add the override file. The Platform then listens on
plain HTTP on the configured host port (default `127.0.0.1:8080`) and needs no TLS secrets.
Set `HERBERGER_PROXY_TRUSTED_PEER` to the proxy's immediate source IP as seen from the Platform
container (this can be a Docker bridge gateway for a host-based proxy). Only that IP can supply
forwarded headers. Configure the proxy to overwrite them, including `X-Forwarded-Proto: https`,
and keep the HTTP listener reachable only by the proxy, especially when Docker translates source
addresses to a shared gateway:

```sh
docker compose -f compose.yaml -f compose.reverse-proxy.yaml --env-file operator.env up -d
```

### With automatic HTTPS (Caddy)

To let the stamp obtain and renew a Let's Encrypt certificate itself, use `compose.caddy.yaml`
instead of the reverse-proxy override. It adds a [Caddy](https://caddyserver.com) container that
terminates TLS for `HERBERGER_PUBLIC_HOST` with the [Caddyfile](Caddyfile) and forwards to the
Platform. The Platform runs in trusted reverse-proxy mode, publishes no port of its own and needs
no TLS secrets. Only Caddy's fixed egress IP can supply forwarded headers. If its default subnet
overlaps another network, set `HERBERGER_CADDY_SUBNET` to an unused subnet and `HERBERGER_CADDY_PEER`
to a free IP inside it. The host name must resolve to this host and TCP 443 must reach it for both
HTTPS traffic and the certificate challenge:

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
| `smtp_password` | `platform` | Required with a nonblank SMTP username; mounted only by `compose.smtp-auth.yaml` |
| `tls_certificate` | `platform` | The PKCS#12 (`.pfx`) certificate for the public host name; not used behind a proxy or with Caddy |
| `tls_certificate_password` | `platform` | The certificate password; not used behind a proxy or with Caddy |

## Configuration

`operator.env` sets these values; `compose.yaml` passes them to the Platform.

| Setting | Platform setting | Required | Meaning |
|---|---|---|---|
| `HERBERGER_CLUB_NAME` | `Herberger__Club__Name` | Yes, on first initialization | The club's display name |
| `HERBERGER_FIRST_ADMINISTRATOR_EMAIL` | `Herberger__Club__FirstAdministratorEmail` | Yes, on first initialization | Receives the first invitation |
| `HERBERGER_PUBLIC_BASE_URL` | `Herberger__PublicBaseUrl` | Yes | HTTPS origin such as `https://club.example.org`; used in invitation, recovery, and job-failure links and Staff job claims |
| `HERBERGER_SMTP_HOST`, `_PORT`, `_USERNAME`, `_FROM`, `_USE_STARTTLS` | `Herberger__Smtp__*` | Host and From: yes | The external relay |
| `HERBERGER_OBJECT_STORE_BUCKET` | `Herberger__ObjectStore__Bucket` | No (default `herberger-media`) | The private media bucket |
| `HERBERGER_HTTPS_PORT` | | No (default `443`) | The host port for HTTPS |
| `HERBERGER_PUBLIC_HOST` | | With Caddy | The host name Caddy serves and gets the certificate for |
| `HERBERGER_PROXY_BIND`, `HERBERGER_HTTP_PORT` | `Herberger__ReverseProxy__Trusted` is enabled by the proxy overrides | No (defaults `127.0.0.1`, `8080`) | Backend bind address and port for your own proxy |
| `HERBERGER_PLATFORM_IMAGE`, `HERBERGER_RUSTFS_IMAGE`, `HERBERGER_CADDY_IMAGE` | | No | Image references |

Serve the Management UI and Platform APIs from the root of that origin, including when using a reverse
proxy. The URL may include a port and a single trailing slash, but not a path prefix, credentials, a
query, or a fragment. Initialization and startup reject a missing or invalid value without printing it.

The base Compose file fixes the internal database and storage endpoints. Other optional
Platform settings can be set in a Compose override under `platform.environment`:

| Platform setting | Default | Meaning |
|---|---|---|
| `Herberger__Database__Host`, `__Port`, `__Name`, `__UserName` | `postgres`, `5432`, `herberger`, `herberger` | PostgreSQL endpoint and account; if replacing the database, configure both `init` and `platform` |
| `Herberger__ObjectStore__Endpoint`, `__Region` | `http://rustfs:9000`, `us-east-1` | Private S3 endpoint and signing region; if changing them, configure both `init` and `platform` |
| `Herberger__Media__MaxSizeBytes`, `__MaxDurationSeconds`, `__MaxWidth`, `__MaxHeight` | `21474836480`, `14400`, `3840`, `2160` | Maximum media size, duration and resolution |
| `Herberger__Jobs__Detection__CpuCores`, `__MemoryMib`, `__RequiresGpu` | `4`, `8192`, `false` | Resources declared on detection jobs |
| `Herberger__Jobs__Render__CpuCores`, `__MemoryMib`, `__RequiresGpu` | `2`, `4096`, `false` | Resources declared on render jobs |

The authoritative contract is
[contracts/operations.md](../../../../specs/20261221-210832-herberger-platform/contracts/operations.md).

Back to the [Platform deployment](../README.md).

**Does not belong here**: local development orchestration, which belongs in
[Herberger.Platform.AppHost](../../src/Herberger.Platform.AppHost/README.md), the Azure resources
a stamp runs on, which belong in [infrastructure](../infrastructure/README.md), or secrets, which
are supplied at runtime and never committed.
