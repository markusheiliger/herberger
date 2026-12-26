using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210009, "Bootstrap diagnostics")]
public sealed class M202612210009_BootstrapDiagnostics : Migration
{
    public override void Up() => Execute.Sql("""
        ALTER TABLE app.initialization ALTER COLUMN version DROP NOT NULL,
            ADD COLUMN failed_step text CHECK (failed_step IN ('configuration', 'object-store', 'club'));
        """);

    public override void Down() => Execute.Sql("""
        DELETE FROM app.initialization WHERE version IS NULL;
        ALTER TABLE app.initialization DROP COLUMN failed_step, ALTER COLUMN version SET NOT NULL;
        """);
}
