using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Videos;

/// <summary>Coordinates rendition uploads and deletion for the same key until the transaction ends.</summary>
public sealed record TryLockPlaybackRenditionQuery(string Key)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            SqlResource.For<TryLockPlaybackRenditionQuery>(),
            new { Key },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
