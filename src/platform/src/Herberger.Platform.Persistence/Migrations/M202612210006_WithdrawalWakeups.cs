using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210006, "Withdrawal wakeups")]
public sealed class M202612210006_WithdrawalWakeups : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.withdrawal_wakeup (
            job_id uuid PRIMARY KEY REFERENCES app.job (id),
            not_before timestamptz NOT NULL
        );
        CREATE INDEX ix_withdrawal_wakeup_due ON app.withdrawal_wakeup (not_before, job_id);
        INSERT INTO app.withdrawal_wakeup (job_id, not_before)
        SELECT id, '-infinity'::timestamptz FROM app.job WHERE state = 'withdrawn';
        """);

    public override void Down() => Execute.Sql("DROP TABLE app.withdrawal_wakeup;");
}
