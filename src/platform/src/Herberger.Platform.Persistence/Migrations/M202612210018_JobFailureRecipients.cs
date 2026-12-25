using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210018, "Snapshot final job failure recipients")]
public sealed class M202612210018_JobFailureRecipients : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.job_failure_recipient (
            job_id uuid NOT NULL REFERENCES app.job_failure_notification (job_id) ON DELETE CASCADE,
            member_id uuid NOT NULL,
            email text NOT NULL,
            PRIMARY KEY (job_id, member_id)
        );

        -- Legacy notices did not retain event-time eligibility. Freeze their remaining recipients
        -- at upgrade, honoring the existing cursor so completed deliveries are not repeated.
        INSERT INTO app.job_failure_recipient (job_id, member_id, email)
        SELECT pending.job_id, member.id, member.email::text
        FROM app.job_failure_notification AS pending
        JOIN app.member AS member ON pending.after_member_id IS NULL OR member.id > pending.after_member_id
        WHERE member.is_administrator AND member.status = 'active' AND member.notification_emails_enabled;
        """);

    public override void Down() => Execute.Sql("DROP TABLE app.job_failure_recipient");
}
