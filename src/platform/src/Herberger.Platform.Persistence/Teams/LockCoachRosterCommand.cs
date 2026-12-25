using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

// Serialize eligibility changes with roster replacements, including newly added assignments.
internal static class LockCoachRosterCommand
{
    internal static Task ExecuteAsync(DbSession session, CancellationToken cancellationToken) =>
        session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For(typeof(LockCoachRosterCommand)),
            transaction: session.Transaction,
            cancellationToken: cancellationToken));
}
