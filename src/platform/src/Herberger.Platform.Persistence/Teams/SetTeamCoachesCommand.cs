using Dapper;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Teams;

/// <summary>
/// Replaces the members who coach a team. Any member who isn't revoked can be assigned, administrators included.
/// Must run inside a transaction. When <see cref="ExpectedVersion"/> is set, the team's version must match;
/// a successful change increases it. Returns the team's new version.
/// </summary>
public sealed record SetTeamCoachesCommand(Guid TeamId, IReadOnlyCollection<Guid> MemberIds, DateTimeOffset Now, int? ExpectedVersion = null)
{
    public async Task<Result<int>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var ids = MemberIds.Distinct().ToArray();
        await LockCoachRosterCommand.ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        var outcome = await session.Connection.QuerySingleAsync<(bool TeamFound, int EligibleCount, int? Version)>(new CommandDefinition(
            SqlResource.For<SetTeamCoachesCommand>(),
            new { TeamId, MemberIds = ids, Now, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (!outcome.TeamFound)
        {
            return Result.Failure<int>(DomainError.Conflict("This team was changed, archived or removed. Reload it and try again."));
        }

        return outcome.EligibleCount == ids.Length && outcome.Version is { } version
            ? Result.Success(version)
            : Result.Failure<int>(DomainError.Validation("Only members whose access isn't revoked can coach a team."));
    }
}
