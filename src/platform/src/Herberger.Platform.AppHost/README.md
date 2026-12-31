# Herberger.Platform.AppHost

The .NET Aspire host that composes the Platform for local development.

Back to [Platform projects](../README.md).

**Belongs here**: orchestration of Platform resources only: the Management Web UI, the REST
API, the database and object storage.

**Does not belong here**: Staff or Client orchestration. Staff Managers and Staff Containers run
separately against the published [Staff HTTPS contract](../../../shared/platform-api/staff.v1.openapi.yaml).
The Client also runs separately, against the [Client HTTPS contract](../../../shared/platform-api/client.v1.openapi.yaml).
Production deployment definitions belong in [`deploy`](../../deploy/README.md).

## Development prerequisites

- The .NET 10 SDK selected by [`global.json`](../../../../global.json)
- Node.js LTS with npm; from the repository root, run
  `npm --prefix src/platform/src/Herberger.Platform.ManagementUi ci`
- A running Docker-compatible container engine for PostgreSQL and RustFS
- A trusted ASP.NET Core development HTTPS certificate for the Platform and Vite:
  `dotnet dev-certs https --trust`

On Linux with OpenSSL, set the trust path before trusting the certificate, and keep it set in
the shell that starts the AppHost or runs the smoke test:

```bash
export SSL_CERT_DIR="$HOME/.aspnet/dev-certs/trust:${SSL_CERT_DIR:-/usr/lib/ssl/certs}"
dotnet dev-certs https --trust
```

These are local development prerequisites, not support claims for any deployment combination.
Production runs as a Docker Compose stamp; see [`deploy`](../../deploy/README.md).

## Run it

From the repository root:

```powershell
dotnet run --project src/platform/src/Herberger.Platform.AppHost
```

`aspire run` from this folder works too. The dashboard lists five resources:

| Resource | What it is |
|----------|------------|
| `postgres` | PostgreSQL with the `herberger` database, on the `herberger-dev-postgres` volume |
| `rustfs` | RustFS object store (S3 on port 9000), on the `herberger-dev-rustfs` volume |
| `initialize` | One-shot run of the Platform with `initialize`: migrations, bucket, club |
| `platform` | Starts after `initialize` succeeds; Aspire probes `/health/ready` on its internal HTTP endpoint |
| `management-ui` | The Vite development server; serves the UI over HTTPS and proxies `/api` to the Platform's HTTPS endpoint |

Open the `management-ui` HTTPS link from the dashboard. Use the Platform's HTTPS link for
direct API calls; its internal HTTP endpoint serves only health probes.

The PostgreSQL password and the S3 keys are generated on first run and kept in this project's
user secrets, so they stay in step with the volumes. To start over, delete both volumes and
clear the user secrets (`dotnet user-secrets clear`).

The development club is "Development club" with first administrator
`admin@herberger.localhost`. The SMTP relay points at `localhost:2525`; nothing listens there
by default, so queued email shows up under **Email deliveries** as failing until you run a
local SMTP sink on that port.

The integration suite starts this host end to end
(`LocalDevelopment/AppHostSmokeTests`), without the development volumes.
