using Dapper;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Teams;

namespace Herberger.Platform.Persistence.Matches;

/// <summary>Archives a match and withdraws its analysis jobs (FR-026).</summary>
public sealed record ArchiveMatchCommand(Guid Id, Guid MemberId, string SecurityStamp, DateTimeOffset Now)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!await CoachWriteAccess.LockAsync(session, MemberId, SecurityStamp, null, Id, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        var (authorized, changed) = await session.Connection.QuerySingleAsync<(bool Authorized, bool Changed)>(new CommandDefinition(
            SqlResource.For<ArchiveMatchCommand>(),
            new { Id, MemberId, Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        if (changed)
        {
            await WithdrawAnalysisCommand.ForMatch(Id, Now).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        }

        return authorized;
    }
}
