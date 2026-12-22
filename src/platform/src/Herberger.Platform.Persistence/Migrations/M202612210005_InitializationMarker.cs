using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>
/// The durable record that <c>initialize</c> ran every step to the end for a migration version. Readiness requires
/// it, so a stamp whose later steps (object store, club) failed after the migrations never reports ready.
/// </summary>
[Migration(202612210005, "InitializationMarker")]
public sealed class M202612210005_InitializationMarker : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.initialization (
            singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
            completed_version bigint NOT NULL,
            completed_at timestamptz NOT NULL
        );
        """);

    public override void Down() => Execute.Sql("DROP TABLE app.initialization;");
}
