using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>One durable deletion receipt per soft-deleted video or artifact.</summary>
[Migration(202612210006, "Media deletion receipts")]
public sealed class M202612210006_MediaDeletionReceipts : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE UNIQUE INDEX ux_media_deletion_video ON app.media_deletion (video_id) WHERE video_id IS NOT NULL;
        CREATE UNIQUE INDEX ux_media_deletion_artifact ON app.media_deletion (artifact_id) WHERE artifact_id IS NOT NULL;
        """);

    public override void Down() => Execute.Sql("""
        DROP INDEX app.ux_media_deletion_artifact;
        DROP INDEX app.ux_media_deletion_video;
        """);
}
