using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210016, "Record recoverable administrator email retries")]
public sealed class M202612210016_EmailRetryReceipts : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.email_retry (
            delivery_id uuid NOT NULL REFERENCES app.email_delivery (id) ON DELETE CASCADE,
            id uuid NOT NULL,
            superseded boolean NOT NULL DEFAULT false,
            PRIMARY KEY (delivery_id, id)
        );
        CREATE INDEX ix_email_retry_current ON app.email_retry (delivery_id) WHERE NOT superseded;
        """);

    public override void Down() => Execute.Sql("DROP TABLE app.email_retry;");
}
