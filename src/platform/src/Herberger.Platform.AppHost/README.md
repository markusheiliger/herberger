# Herberger.Platform.AppHost

The .NET Aspire host that composes the Platform for local development.

Back to [Platform projects](../README.md).

**Belongs here**: orchestration of Platform resources only: the Management Web UI, the REST
API, the database and object storage.

**Does not belong here**: references to Staff or Client folders. Staff and the Client run
independently and reach the Platform only through its published interfaces. Production
deployment definitions belong in [`deploy`](../../deploy/README.md).

## Development prerequisites

- The .NET SDK selected by the repository's [`global.json`](../../../../global.json).
  Run `dotnet dev-certs https --trust` to set up the local HTTPS development certificate.
  On Linux, first run
  `export SSL_CERT_DIR="$HOME/.aspnet/dev-certs/trust:${SSL_CERT_DIR:-/usr/lib/ssl/certs}"`
  in the shell that will run the AppHost or its integration tests.
- Node.js LTS with npm. From the repository root, install the UI dependencies once with
  `npm ci --prefix src/platform/src/Herberger.Platform.ManagementUi`.
- A running Docker-compatible container engine for PostgreSQL and RustFS.
- FFmpeg and ffprobe on `PATH` if you are developing video features.

These are local development prerequisites, not deployment support claims. For the
production Docker Compose stamp, see [`deploy`](../../deploy/README.md).

## Run it

From the repository root, start the whole local Platform with one command:

```sh
dotnet run --project src/platform/src/Herberger.Platform.AppHost
```

Open the Aspire dashboard URL printed in the terminal. It lists five workloads:

| Resource | What it is |
|----------|------------|
| `postgres` | PostgreSQL with the `herberger` database, on the `herberger-dev-postgres` volume |
| `rustfs` | RustFS object store (S3 on port 9000), on the `herberger-dev-rustfs` volume |
| `initialize` | One-shot run of the Platform with `initialize`: migrations, bucket, club |
| `platform` | The Platform; starts only after `initialize` finished successfully |
| `management-ui` | The Vite development server for the Management Web UI, proxying `/api` to `platform` |

Open the `management-ui` endpoint using its `https://localhost` URL. Aspire supplies the local
development certificate to Vite, which proxies `/api` and `/health` to the Platform over HTTPS.
Use the HTTPS endpoint for direct API calls as well; the Platform's HTTP endpoint answers health
probes only and rejects application requests. `/health/ready` returns `{"status":"ready"}` once
startup is complete.

Staff components are not started by Aspire. Run them separately against the Platform's HTTPS
endpoint using the [published Staff contracts](../../../shared/platform-api/README.md).

The PostgreSQL password and the S3 keys are generated on first run and kept in this project's
user secrets, so they stay in step with the volumes. To start over, delete both volumes and
clear the user secrets (`dotnet user-secrets clear`).

The development club is "Development club" with first administrator
`admin@herberger.localhost`. The SMTP relay points at `localhost:2525`; nothing listens there
by default, so queued email shows up under **Email deliveries** as failing until you run a
local SMTP sink on that port.

The integration suite starts this host end to end
(`LocalDevelopment/AppHostSmokeTests`), without the development volumes.
