using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Records multipart target keys before starting S3 uploads so interrupted creations can be recovered.</summary>
[Migration(202612210008, "UploadCreations")]
public sealed class M202612210008_UploadCreations : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.upload_creation (
            target_key text PRIMARY KEY,
            cleanup_after timestamptz NOT NULL
        );
        CREATE INDEX ix_upload_creation_cleanup ON app.upload_creation (cleanup_after, target_key);
        """);

    public override void Down() => Execute.Sql("DROP TABLE app.upload_creation;");
}
