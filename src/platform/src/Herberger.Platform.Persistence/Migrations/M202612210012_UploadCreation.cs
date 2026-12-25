using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210012, "Durable multipart creation intents")]
public sealed class M202612210012_UploadCreation : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.upload_creation (
            target_key text PRIMARY KEY,
            cleanup_due_at timestamptz NOT NULL
        );
        CREATE INDEX ix_upload_creation_due ON app.upload_creation (cleanup_due_at, target_key);
        """);

    public override void Down() => Execute.Sql("DROP TABLE app.upload_creation;");
}
