using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Videos;

/// <summary>The stored objects of a deleted video, which the caller removes from the object store.</summary>
public sealed record DeletedVideo(string SourceKey, string? PlaybackKey);

/// <summary>
/// Marks a video deleted (FR-026). Returns its object-store keys, or null when the version is stale or the video
/// is already deleted.
/// </summary>
public sealed record DeleteVideoCommand(Guid Id, DateTimeOffset Now, int ExpectedVersion)
{
    public Task<DeletedVideo?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<DeletedVideo>(new CommandDefinition(
            SqlResource.For<DeleteVideoCommand>(),
            new { Id, Now, ExpectedVersion },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
