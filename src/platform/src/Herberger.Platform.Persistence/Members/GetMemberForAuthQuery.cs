using Dapper;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Members;

/// <summary>Loads one member by ID or by email (case-insensitive) for sign-in and per-request checks.</summary>
public sealed record GetMemberForAuthQuery(Guid? Id, string? Email)
{
    public static GetMemberForAuthQuery ById(Guid id) => new(id, null);

    public static GetMemberForAuthQuery ByEmail(string email) => new(null, email);

    public async Task<Member?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var row = await session.Connection.QuerySingleOrDefaultAsync<MemberRow>(new CommandDefinition(
            SqlResource.For<GetMemberForAuthQuery>(),
            new { Id, Email },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return row?.ToMember();
    }
}
