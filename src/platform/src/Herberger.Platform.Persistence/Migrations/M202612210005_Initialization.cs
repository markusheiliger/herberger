using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Records the schema version for which one-shot initialization completed.</summary>
[Migration(202612210005, "Initialization")]
public sealed class M202612210005_Initialization : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.initialization (
            singleton boolean PRIMARY KEY CHECK (singleton),
            version bigint NOT NULL
        );
        """);

    public override void Down() => Execute.Sql("DROP TABLE app.initialization;");
}
