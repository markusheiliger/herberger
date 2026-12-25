using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

[Migration(202612210019, "Record the last explicit coach roster replacement")]
public sealed class M202612210019_CoachRosterVersion : Migration
{
    public override void Up() => Execute.Sql("ALTER TABLE app.team ADD COLUMN coach_assignment_version integer NOT NULL DEFAULT 0");

    public override void Down() => Execute.Sql("ALTER TABLE app.team DROP COLUMN coach_assignment_version");
}
