using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Marks an open session completed with the record it produced. Returns false when another request completed or aborted it first.</summary>
public sealed record CompleteUploadSessionCommand(Guid Id, Guid ResultId, DateTimeOffset Now)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleAsync<bool>(new CommandDefinition(
            SqlResource.For<CompleteUploadSessionCommand>(),
            new { Id, ResultId, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
