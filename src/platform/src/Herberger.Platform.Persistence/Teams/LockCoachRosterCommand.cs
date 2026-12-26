using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

/// <summary>Serializes eligibility changes with roster replacements, including newly added assignments.</summary>
public static class LockCoachRosterCommand
{
    public static Task ExecuteAsync(DbSession session, CancellationToken cancellationToken) =>
        session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For(typeof(LockCoachRosterCommand)),
            transaction: session.Transaction,
            cancellationToken: cancellationToken));
}
