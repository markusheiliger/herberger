using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210010, "Rotate failed media intake starts behind untried work")]
public sealed class M202612210010_IntakeStartOrder : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE SEQUENCE app.intake_start_order;
        ALTER TABLE app.video ADD COLUMN intake_start_order bigint NOT NULL DEFAULT 0;
        CREATE INDEX ix_pending_video_intake_order ON app.video (intake_start_order, created_at, id)
            WHERE deleted_at IS NULL AND inspection_state = 'pending';
        """);

    public override void Down() => Execute.Sql("""
        DROP INDEX app.ix_pending_video_intake_order;
        ALTER TABLE app.video DROP COLUMN intake_start_order;
        DROP SEQUENCE app.intake_start_order;
        """);
}
