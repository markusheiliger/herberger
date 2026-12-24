# Herberger.Platform.Persistence

PostgreSQL access for the Platform: Dapper with CQRS-style commands and queries, and the
FluentMigrator schema migrations.

Each command and query is a class with a co-located `.sql` file embedded as a resource, grouped
by area (`Members`, `Teams`, `Matches`, `Videos`, `Uploads`, `Analyses`, `Staff`, `Email`,
`AccessDenials`, `Club`, `Recovery`). `Migrations` holds the versioned schema, applied only by
`initialize`; the Platform refuses to report ready on an older schema. Workflow Core keeps its
own state in the `wfc` schema of the same database.

Integration tests use PostgreSQL to exercise migration replay, persistence across a Platform
restart, and resumption of workflows and pending work. They do not qualify other databases
or establish support for other PostgreSQL versions.

Back to [Platform projects](../README.md).

**Does not belong here**: object storage access, which belongs in
[Herberger.Platform.Storage](../Herberger.Platform.Storage/README.md), or HTTP endpoints, which
belong in [Herberger.Platform.Api](../Herberger.Platform.Api/README.md).
