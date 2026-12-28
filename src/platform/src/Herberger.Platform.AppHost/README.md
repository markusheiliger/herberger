# Herberger.Platform.AppHost

The .NET Aspire host that composes the Platform for local development.

Back to [Platform projects](../README.md).

**Belongs here**: orchestration of Platform resources only: the Management Web UI, the REST
API, the database and object storage.

**Does not belong here**: references to Staff or Client folders. Staff and the Client run
independently and reach the Platform only through its published interfaces. Production
deployment definitions belong in [`deploy`](../../deploy/README.md). In particular, run Staff
components separately against the [published Staff API contract](../../../shared/platform-api/staff.v1.openapi.yaml).

## Run it

After setting up the [development prerequisites](#development-prerequisites), start everything
with one command from the repository root:

```powershell
dotnet run --project src/platform/src/Herberger.Platform.AppHost
```

`aspire run` from this folder works too. The dashboard lists five resources:

| Resource | What it is |
|----------|------------|
| `postgres` | PostgreSQL with the `herberger` database, on the `herberger-dev-postgres` volume |
| `rustfs` | RustFS object store (S3 on port 9000), on the `herberger-dev-rustfs` volume |
| `initialize` | One-shot run of the Platform with `initialize`: migrations, bucket, club |
| `platform` | The Platform; starts only after `initialize` finished successfully |
| `management-ui` | The Vite HTTPS development server for the Management Web UI, proxying `/api` to the Platform's HTTPS endpoint |

Open the `management-ui` HTTPS URL in the dashboard. The Platform's HTTPS `/health/ready`
endpoint returns `{"status":"ready"}` after initialization. Aspire uses the Platform's internal
HTTP endpoint for its readiness probe; that listener does not serve API or UI traffic.

The PostgreSQL password and the S3 keys are generated on first run and kept in this project's
user secrets, so they stay in step with the volumes. To start over, delete both volumes and
clear the user secrets (`dotnet user-secrets clear`).

The development club is "Development club" with first administrator
`admin@herberger.localhost`. The SMTP relay points at `localhost:2525`; nothing listens there
by default, so queued email shows up under **Email deliveries** as failing until you run a
local SMTP sink on that port.

## Development prerequisites

- .NET 10 SDK
- Node.js LTS with npm; from the repository root, run
  `npm --prefix src/platform/src/Herberger.Platform.ManagementUi ci`
- A running Docker-compatible container engine for PostgreSQL and RustFS
- A trusted localhost development certificate. On Linux, set `SSL_CERT_DIR` before trusting it
  and keep it set in the shell that starts AppHost or runs the integration suite:

  ```bash
  export SSL_CERT_DIR="$HOME/.aspnet/dev-certs/trust:${SSL_CERT_DIR:-/usr/lib/ssl/certs}"
  dotnet dev-certs https --trust
  ```

  On other development systems, run `dotnet dev-certs https --trust` and follow the trust prompt.

These are prerequisites for working on the Platform, not support claims for running it.
Production runs as a Docker Compose stamp; see [`deploy`](../../deploy/README.md).

The integration suite starts this host end to end
(`LocalDevelopment/AppHostSmokeTests`), without the development volumes.
