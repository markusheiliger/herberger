using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Tracks attempts ended by revocation whose jobs still need to be settled.</summary>
[Migration(202612210010, "RevokedAttemptSettlement")]
public sealed class M202612210010_RevokedAttemptSettlement : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE app.job_attempt ADD COLUMN revocation_pending boolean NOT NULL DEFAULT false;
        CREATE INDEX ix_job_attempt_revocation_pending ON app.job_attempt (id) WHERE revocation_pending;
        """);

    public override void Down() => Execute.Sql("ALTER TABLE app.job_attempt DROP COLUMN revocation_pending;");
}
