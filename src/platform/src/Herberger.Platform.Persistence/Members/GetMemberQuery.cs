using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>Reads one member for administration, including revoked members, without authentication data.</summary>
public sealed record GetMemberQuery(Guid Id)
{
    public Task<MemberRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<MemberRow>(new CommandDefinition(
            SqlResource.For<GetMemberQuery>(),
            new { Id },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
