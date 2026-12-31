using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Club;

/// <summary>
/// Creates the stamp's single club row when it is absent (data-model.md Club). Returns whether a club exists
/// afterwards; without a <see cref="Name"/> nothing is created.
/// </summary>
public sealed record EnsureClubCommand(Guid Id, string? Name, DateTimeOffset Now)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        // Serialize the entire club and invitation transaction, not just the member insert.
        using var results = await session.Connection.QueryMultipleAsync(new CommandDefinition(
            SqlResource.For<EnsureClubCommand>(),
            new { Id, Name = Name?.Trim(), Now },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        await results.ReadAsync().ConfigureAwait(false);
        return await results.ReadSingleAsync<bool>().ConfigureAwait(false);
    }
}
