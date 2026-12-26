using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210008, "Durable video intake")]
public sealed class M202612210008_VideoIntake : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE app.video ADD COLUMN intake_workflow_id text,
            ADD COLUMN intake_not_before timestamptz NOT NULL DEFAULT '-infinity';
        CREATE INDEX ix_video_pending_intake ON app.video (intake_not_before, created_at, id)
            WHERE inspection_state = 'pending' AND deleted_at IS NULL AND intake_workflow_id IS NULL;
        """);

    public override void Down() => Execute.Sql("""
        DROP INDEX app.ix_video_pending_intake;
        ALTER TABLE app.video DROP COLUMN intake_workflow_id, DROP COLUMN intake_not_before;
        """);
}
