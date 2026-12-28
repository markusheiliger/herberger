using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Enforces a single club and adds outbox sending leases and retry receipts.</summary>
[Migration(202612210005, "Foundation constraints")]
public sealed class M202612210005_FoundationConstraints : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE UNIQUE INDEX ux_club_singleton ON app.club ((true));

        ALTER TABLE app.email_delivery
            DROP CONSTRAINT email_delivery_status_check,
            ADD COLUMN sending_until timestamptz NULL,
            ADD CONSTRAINT email_delivery_status_check CHECK (status IN ('queued', 'sending', 'sent', 'failed')),
            ADD CONSTRAINT email_delivery_sending_lease CHECK ((status = 'sending') = (sending_until IS NOT NULL));
        CREATE INDEX ix_email_delivery_sending ON app.email_delivery (sending_until) WHERE status = 'sending';

        CREATE TABLE app.email_retry_receipt (
            email_delivery_id uuid NOT NULL REFERENCES app.email_delivery (id),
            operation_id uuid NOT NULL,
            status text NOT NULL CHECK (status IN ('queued', 'sent', 'failed')),
            created_at timestamptz NOT NULL,
            PRIMARY KEY (email_delivery_id, operation_id)
        );
        """);

    public override void Down() => Execute.Sql("""
        DROP TABLE app.email_retry_receipt;
        DROP INDEX app.ix_email_delivery_sending;
        UPDATE app.email_delivery SET status = 'failed', sending_until = NULL, last_error = 'Delivery uncertain'
        WHERE status = 'sending';
        ALTER TABLE app.email_delivery
            DROP CONSTRAINT email_delivery_sending_lease,
            DROP CONSTRAINT email_delivery_status_check,
            DROP COLUMN sending_until,
            ADD CONSTRAINT email_delivery_status_check CHECK (status IN ('queued', 'sent', 'failed'));
        DROP INDEX app.ux_club_singleton;
        """);
}
