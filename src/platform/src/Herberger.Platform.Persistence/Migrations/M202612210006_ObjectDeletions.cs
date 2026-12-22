using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>
/// The object-store keys whose deletion was committed with a deleted video or artifact but not yet carried out, so a
/// failed or interrupted deletion is retried until the object is gone (FR-026).
/// </summary>
[Migration(202612210006, "ObjectDeletions")]
public sealed class M202612210006_ObjectDeletions : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.object_deletion (
            object_key text PRIMARY KEY,
            queued_at timestamptz NOT NULL
        );
        """);

    public override void Down() => Execute.Sql("DROP TABLE app.object_deletion;");
}
