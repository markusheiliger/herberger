using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210007, "Media object cleanup")]
public sealed class M202612210007_MediaCleanup : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.media_cleanup (
            object_key text PRIMARY KEY,
            not_before timestamptz NOT NULL
        );
        CREATE INDEX ix_media_cleanup_due ON app.media_cleanup (not_before, object_key);
        """);

    public override void Down() => Execute.Sql("DROP TABLE app.media_cleanup;");
}
