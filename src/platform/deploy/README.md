# Platform deployment

<<<<<<< HEAD
A stamp is one Docker Compose project that serves exactly one club. It runs four services
and nothing else:

| Service | Role | Exposed |
|---|---|---|
| `platform` | Serves the REST APIs and the Management Web UI | HTTPS host port (default `443`, container port `8443`) |
| `init` | The same image, run once with `initialize`: migrations, private bucket, first administrator | Nothing; exits |
| `postgres` | Club data and workflow state | Internal network only |
| `rustfs` | Private media and artifacts (S3-compatible) | Internal network only |

`platform` starts only after `init` completed successfully and `postgres` and `rustfs` are
healthy. Until initialization has succeeded, `/health/ready` reports a non-ready status and
every other request gets `503 not-ready`. The `platform` service has a 1 GiB memory limit
without swap; it includes native media processes running in the same container.

No host operating system, CPU architecture or hardware is claimed as supported. The images are
Linux images; whether a given host runs them is for the operator to verify.

## Deploy a stamp

1. Build the Platform image from the repository root, or set `HERBERGER_PLATFORM_IMAGE` to an
   image you already have:

   ```sh
   docker build -f src/platform/src/Herberger.Platform.Api/Dockerfile -t herberger-platform:latest .
   ```

2. In this folder, copy `operator.env.example` to `operator.env` and replace every value.
3. Create the secret files in `./secrets` (see below). The folder is never committed.
4. Start the stamp:

   ```sh
   docker compose --env-file operator.env up -d
   ```

5. Check that `init` exited with code `0` (`docker compose ps -a`) and that `platform` is
   healthy. The first administrator receives an invitation email.

Running `init` again (`docker compose --env-file operator.env run --rm init`) on an
up-to-date stamp changes nothing and exits `0`. When it fails, it exits non-zero and its log
names the step that failed: `configuration`, `migrations`, `object-store` or `club`.

### Behind your own reverse proxy

When a proxy you operate terminates TLS, add the override file. The Platform then listens on
plain HTTP on the configured host port (default `127.0.0.1:8080`), trusts forwarded headers,
and needs no TLS secrets:

```sh
docker compose -f compose.yaml -f compose.reverse-proxy.yaml --env-file operator.env up -d
```

## Secrets

Each secret is a file in `./secrets`, mounted under `/run/secrets`. Secrets are never
environment variables and are never committed. Trailing newlines are ignored. A missing
required secret stops `init` and `platform` with a message that names the secret but never
shows a value.

| Secret file | Used by | Content |
|---|---|---|
| `postgres_password` | `postgres`, `init`, `platform` | The database password |
| `s3_access_key`, `s3_secret_key` | `rustfs`, `init`, `platform` | The object-store credentials |
| `smtp_password` | `platform` | The relay password; leave the file empty when the relay needs no authentication |
| `tls_certificate` | `platform` | The PKCS#12 (`.pfx`) certificate for the public host name; not used behind a proxy |
| `tls_certificate_password` | `platform` | The certificate password; not used behind a proxy |

## Configuration

`operator.env` sets these values; `compose.yaml` passes them to the Platform.

| Setting | Platform setting | Required | Meaning |
|---|---|---|---|
| `HERBERGER_CLUB_NAME` | `Herberger__Club__Name` | Yes, on first initialization | The club's display name |
| `HERBERGER_FIRST_ADMINISTRATOR_EMAIL` | `Herberger__Club__FirstAdministratorEmail` | Yes, on first initialization | Receives the first invitation |
| `HERBERGER_PUBLIC_BASE_URL` | `Herberger__PublicBaseUrl` | Yes | Used in email links |
| `HERBERGER_SMTP_HOST`, `_PORT`, `_USERNAME`, `_FROM`, `_USE_STARTTLS` | `Herberger__Smtp__*` | Host and From: yes | The external relay |
| `HERBERGER_OBJECT_STORE_BUCKET` | `Herberger__ObjectStore__Bucket` | No | The private media bucket |
| `HERBERGER_HTTPS_PORT` | | No (default `443`) | The host port for HTTPS |
| `HERBERGER_PLATFORM_IMAGE`, `HERBERGER_RUSTFS_IMAGE` | | No | Image references |

`compose.yaml` fixes the database settings (`Herberger__Database__Host`, `__Port`, `__Name`,
`__UserName`) and the object-store endpoint (`Herberger__ObjectStore__Endpoint`) to the stamp's
own services. The media limits (`Herberger__Media__MaxSizeBytes`, `__MaxDurationSeconds`,
`__MaxWidth`, `__MaxHeight`) are optional; add them to the `platform` environment to change the
defaults.

The authoritative contract is
[contracts/operations.md](../../../specs/20261221-210832-herberger-platform/contracts/operations.md).
=======
How the Platform is deployed. A stamp serves exactly one club.
>>>>>>> origin/main

Back to the [Platform README](../README.md).

| Folder | Contents |
|---|---|
| [workload](workload/README.md) | The Docker Compose stamp that runs on any host, its operator settings and secrets, and the script that installs it on an Azure VM |
| [infrastructure](infrastructure/README.md) | The Azure resources a stamp runs on, as a Bicep deployment at subscription scope |

The Deploy workflow (`.github/workflows/deploy.yml`) deploys stamps to Azure through the
Platform's [deploy action](../actions/deploy/README.md).

**Does not belong here**: local development orchestration, which belongs in
[Herberger.Platform.AppHost](../src/Herberger.Platform.AppHost/README.md), or CI steps, which belong
in [actions](../actions/README.md).
