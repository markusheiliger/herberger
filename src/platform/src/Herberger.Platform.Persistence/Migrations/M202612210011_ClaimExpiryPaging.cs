using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Indexes open attempts in stale-claim sweep order.</summary>
[Migration(202612210011, "ClaimExpiryPaging")]
public sealed class M202612210011_ClaimExpiryPaging : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE INDEX ix_job_attempt_expiry ON app.job_attempt (COALESCE(last_progress_at, claimed_at), id)
        WHERE ended_at IS NULL;
        DROP INDEX app.ix_job_attempt_open;
        """);

    public override void Down() => Execute.Sql("""
        CREATE INDEX ix_job_attempt_open ON app.job_attempt (claimed_at) WHERE ended_at IS NULL;
        DROP INDEX app.ix_job_attempt_expiry;
        """);
}
