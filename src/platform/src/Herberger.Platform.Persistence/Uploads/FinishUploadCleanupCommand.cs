using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Records that the stored parts and any completed object have been removed.</summary>
public sealed record FinishUploadCleanupCommand(Guid Id)
{
    public Task<int> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<FinishUploadCleanupCommand>(),
            new { Id },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
