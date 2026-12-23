using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Indexes team assignments in roster page order.</summary>
[Migration(202612210009, "TeamRosterPaging")]
public sealed class M202612210009_TeamRosterPaging : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE INDEX ix_team_assignment_roster ON app.team_assignment (team_id, assigned_at, member_id);
        """);

    public override void Down() => Execute.Sql("DROP INDEX app.ix_team_assignment_roster;");
}
