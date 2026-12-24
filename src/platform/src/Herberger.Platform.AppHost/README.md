# Herberger.Platform.AppHost

The .NET Aspire host that composes the Platform for local development.

Back to [Platform projects](../README.md).

**Belongs here**: orchestration of Platform resources only: the Management Web UI, the REST
API, the database and object storage.

**Does not belong here**: references to Staff or Client folders. Staff and the Client run
separately and reach the local API only through the Platform's
[published contracts](../../../../specs/20261221-210832-herberger-platform/contracts/).
Production deployment definitions belong in [`deploy`](../../deploy/README.md).

## Development prerequisites

- The .NET 10 SDK selected by [`global.json`](../../../../global.json).
- A current Node.js LTS release with npm for the Vite development server.
- A running Docker-compatible container engine for PostgreSQL and RustFS.

These are local development prerequisites, not platform support claims. Production runs as
a Docker Compose stamp; see [`deploy`](../../deploy/README.md).

## Run it

From the repository root, start the local stack with one command:

```sh
dotnet run --project src/platform/src/Herberger.Platform.AppHost
```

Open the Aspire dashboard URL printed in the terminal. It shows the five application
workloads and their status:

| Resource | What it is |
|----------|------------|
| `postgres` | PostgreSQL with the `herberger` database, on the `herberger-dev-postgres` volume |
| `rustfs` | RustFS object store (S3 on port 9000), on the `herberger-dev-rustfs` volume |
| `initialize` | One-shot run of the Platform with `initialize`: migrations, bucket, club |
| `platform` | The Platform; starts only after `initialize` finished successfully |
| `management-ui` | The Vite development server for the Management Web UI, proxying `/api` to `platform` |

Open the `management-ui` endpoint in the dashboard to use the UI. The `platform` endpoint's
`/health/ready` route returns `{"status":"ready"}` after successful initialization.

The PostgreSQL password and the S3 keys are generated on first run and kept in this project's
user secrets, so they stay in step with the volumes. To start over, delete both volumes and
clear the user secrets (`dotnet user-secrets clear`).

The development club is "Development club" with first administrator
`admin@herberger.localhost`. The SMTP relay points at `localhost:2525`; nothing listens there
by default, so queued email shows up under **Email deliveries** as failing until you run a
local SMTP sink on that port.

The integration suite starts this host end to end
(`LocalDevelopment/AppHostSmokeTests`), without the development volumes.
