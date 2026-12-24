using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210008, "Track Management media deletions")]
public sealed class M202612210008_MediaCleanupStatus : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.media_deletion (
            id uuid PRIMARY KEY,
            object_keys text[] NOT NULL
        );
        """);

    public override void Down() => Execute.Sql("DROP TABLE app.media_deletion;");
}
