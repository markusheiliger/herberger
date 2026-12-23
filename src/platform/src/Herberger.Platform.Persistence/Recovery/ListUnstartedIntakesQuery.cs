using Dapper;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>
/// Pending, undeleted videos without a media intake workflow (FR-024): the Platform stopped, or failed, between
/// committing the upload and starting the intake. <paramref name="VideoId"/> narrows the result to one video.
/// </summary>
public sealed record ListUnstartedIntakesQuery(string DefinitionId, int Limit, KeysetCursor? After = null, Guid? VideoId = null)
{
    public async Task<IReadOnlyList<Candidate>> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.QueryAsync<Candidate>(new CommandDefinition(
            SqlResource.For<ListUnstartedIntakesQuery>(),
            new { DefinitionId, VideoId, Limit, AfterCreatedAt = After?.CreatedAt, AfterId = After?.Id },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }

    public sealed record Candidate
    {
        public Guid Id { get; init; }

        public DateTimeOffset CreatedAt { get; init; }
    }
}
