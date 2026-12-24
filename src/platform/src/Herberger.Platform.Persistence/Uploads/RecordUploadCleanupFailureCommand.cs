using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Moves failed sessions behind less-tried work without changing inactivity or hiding cleanup state.</summary>
public sealed record RecordUploadCleanupFailureCommand(Guid Id)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE app.upload_session SET cleanup_failures = cleanup_failures + 1
            WHERE id = @Id AND (status = 'open' OR multipart_cleanup_pending)
            """, new { Id }, session.Transaction, cancellationToken: cancellationToken));
    }
}
