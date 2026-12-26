# Herberger.Platform.Persistence

PostgreSQL access for the Platform: Dapper with CQRS-style commands and queries, and the
FluentMigrator schema migrations.

Commands and queries load co-located `.sql` files as embedded resources. Classes with multiple
statements use `<Class>.<Statement>.sql`. Files are grouped by area
(`Members`, `Teams`, `Matches`, `Videos`, `Uploads`, `Analyses`, `Staff`, `Email`,
`AccessDenials`, `Club`, `Recovery`). `Migrations` holds the versioned schema, applied only by
`initialize`; the Platform refuses to report ready on an older schema. Workflow Core keeps its
own state in the `wfc` schema of the same database.

Integration tests use PostgreSQL in Testcontainers to verify first-time migration, repeatable
initialization, older-schema readiness rejection and workflow recovery across Platform restarts.

Back to [Platform projects](../README.md).

**Does not belong here**: object storage access, which belongs in
[Herberger.Platform.Storage](../Herberger.Platform.Storage/README.md), or HTTP endpoints, which
belong in [Herberger.Platform.Api](../Herberger.Platform.Api/README.md).
