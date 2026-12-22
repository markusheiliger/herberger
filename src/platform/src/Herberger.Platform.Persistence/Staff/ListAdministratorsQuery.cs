using Dapper;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Staff;

/// <summary>Every active member with administrator access, for notification rules that filter further.</summary>
public static class ListAdministratorsQuery
{
    public static async Task<IReadOnlyList<Member>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<MemberRow>(new CommandDefinition(
            SqlResource.For(typeof(ListAdministratorsQuery)),
            null,
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(r => r.ToMember()).ToList();
    }
}
