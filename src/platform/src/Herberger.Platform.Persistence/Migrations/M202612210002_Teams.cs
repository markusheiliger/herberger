using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Teams and team assignments, which User Stories 2, 3 and 4 all depend on.</summary>
[Migration(202612210002, "Teams")]
public sealed class M202612210002_Teams : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE TABLE app.team (
            id uuid PRIMARY KEY,
            name text NOT NULL CHECK (char_length(name) BETWEEN 1 AND 120),
            archived_at timestamptz NULL,
            created_at timestamptz NOT NULL,
            version integer NOT NULL DEFAULT 1
        );
        CREATE UNIQUE INDEX ux_team_name_active ON app.team (lower(name)) WHERE archived_at IS NULL;
        CREATE INDEX ix_team_list ON app.team (created_at, id);

        CREATE TABLE app.team_assignment (
            team_id uuid NOT NULL REFERENCES app.team (id),
            member_id uuid NOT NULL REFERENCES app.member (id),
            assigned_at timestamptz NOT NULL,
            PRIMARY KEY (team_id, member_id)
        );
        CREATE INDEX ix_team_assignment_member ON app.team_assignment (member_id);
        """);

    public override void Down() => Execute.Sql("""
        DROP TABLE app.team_assignment;
        DROP TABLE app.team;
        """);
}
