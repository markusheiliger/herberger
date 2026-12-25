using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210010, "Job failure notifications")]
public sealed class M202612210010_JobFailureNotifications : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.job_failure_notification (
            job_id uuid PRIMARY KEY REFERENCES app.job (id),
            after_member_id uuid
        );
        CREATE INDEX ix_job_attempt_open_id ON app.job_attempt (id) WHERE ended_at IS NULL;
        """);

    public override void Down() => Execute.Sql("""
        DROP INDEX app.ix_job_attempt_open_id;
        DROP TABLE app.job_failure_notification;
        """);
}
