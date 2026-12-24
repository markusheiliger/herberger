using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Keeps deleted media objects eligible for cleanup until the object store confirms removal.</summary>
[Migration(202612210006, "Queue deleted media objects")]
public sealed class M202612210006_MediaCleanup : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.media_cleanup (
            object_key text PRIMARY KEY,
            attempts bigint NOT NULL DEFAULT 0
        );
        CREATE INDEX ix_media_cleanup_attempts ON app.media_cleanup (attempts, object_key);
        """);

    public override void Down() => Execute.Sql("DROP TABLE app.media_cleanup;");
}
