using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210017, "Track retries settling revoked Staff Manager attempts")]
public sealed class M202612210017_RevocationSettlement : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE app.staff_manager ADD COLUMN settlement_retrying boolean NOT NULL DEFAULT false;
        CREATE INDEX ix_job_attempt_open_manager ON app.job_attempt (manager_id) WHERE ended_at IS NULL;
        """);

    public override void Down() => Execute.Sql("""
        DROP INDEX app.ix_job_attempt_open_manager;
        ALTER TABLE app.staff_manager DROP COLUMN settlement_retrying;
        """);
}
