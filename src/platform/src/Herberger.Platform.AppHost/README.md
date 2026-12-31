# Herberger.Platform.AppHost

The .NET Aspire host that composes the Platform for local development.

Back to [Platform projects](../README.md).

**Belongs here**: orchestration of Platform resources only: the Management Web UI, the REST
API, the database and object storage.

**Does not belong here**: references to Staff or Client folders. Staff and the Client run
independently and reach the Platform only through its published interfaces. Production
deployment definitions belong in [`deploy`](../../deploy/README.md).

## Run it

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
| `management-ui` | The Vite development server for the Management Web UI, proxying `/api` to `platform` |

The PostgreSQL password and the S3 keys are generated on first run and kept in this project's
user secrets, so they stay in step with the volumes. To start over, delete both volumes and
clear the user secrets (`dotnet user-secrets clear`).

The development club is "Development club" with first administrator
`admin@herberger.localhost`. The SMTP relay points at `localhost:2525`; nothing listens there
by default, so queued email shows up under **Email deliveries** as failing until you run a
local SMTP sink on that port.

## Development prerequisites

- .NET 10 SDK
- A local ASP.NET Core development HTTPS certificate (`dotnet dev-certs https --trust`)
- Node.js with npm, after `npm install` in
  [`Herberger.Platform.ManagementUi`](../Herberger.Platform.ManagementUi/README.md)
- A running Docker-compatible container engine for PostgreSQL and RustFS

These are prerequisites for working on the Platform, not support claims for running it.
Production runs as a Docker Compose stamp; see [`deploy`](../../deploy/README.md).

The integration suite starts this host end to end
(`LocalDevelopment/AppHostSmokeTests`), without the development volumes.
