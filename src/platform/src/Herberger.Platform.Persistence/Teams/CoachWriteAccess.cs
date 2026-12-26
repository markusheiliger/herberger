using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

internal static class CoachWriteAccess
{
    internal static async Task<bool> LockAsync(
        DbSession session, Guid memberId, string securityStamp, Guid? teamId, Guid? matchId, CancellationToken cancellationToken)
    {
        if (session.Transaction is null)
        {
            throw new InvalidOperationException("Coaching write access requires a transaction.");
        }

        if (!await session.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(
            SqlResource.For(typeof(CoachWriteAccess), "LockMember"), new { MemberId = memberId, SecurityStamp = securityStamp }, session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false))
        {
            return false;
        }

        return await session.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(
            SqlResource.For(typeof(CoachWriteAccess), "LockTeam"), new { TeamId = teamId, MatchId = matchId }, session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
