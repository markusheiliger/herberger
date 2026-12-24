using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210009, "Track multipart upload creation before contacting storage")]
public sealed class M202612210009_UploadCreation : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.upload_creation (
            id uuid PRIMARY KEY,
            object_key text NOT NULL UNIQUE,
            created_at timestamptz NOT NULL
        );
        CREATE INDEX ix_upload_creation_age ON app.upload_creation (created_at, id);
        """);

    public override void Down() => Execute.Sql("DROP TABLE app.upload_creation;");
}
