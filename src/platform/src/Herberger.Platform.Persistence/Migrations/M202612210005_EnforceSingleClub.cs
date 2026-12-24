using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Enforces a single club on both new and previously initialized stamps (FR-034).</summary>
[Migration(202612210005, "Enforce single club")]
public sealed class M202612210005_EnforceSingleClub : Migration
{
    public override void Up() => Execute.Sql("CREATE UNIQUE INDEX ux_club_singleton ON app.club ((true));");

    public override void Down() => Execute.Sql("DROP INDEX app.ux_club_singleton;");
}
