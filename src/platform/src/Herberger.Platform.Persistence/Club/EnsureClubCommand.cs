using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Club;

/// <summary>
/// Creates the stamp's single club row when it is absent (data-model.md Club). Returns whether a club exists
/// afterwards; without a <see cref="Name"/> nothing is created.
/// </summary>
public sealed record EnsureClubCommand(Guid Id, string? Name, DateTimeOffset Now)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            SqlResource.For<EnsureClubCommand>(),
            new { Id, Name = Name?.Trim(), Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
