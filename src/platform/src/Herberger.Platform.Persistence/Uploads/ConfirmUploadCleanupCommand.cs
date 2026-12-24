using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Acknowledges cleanup after the bucket has removed the upload and any finalized object.</summary>
public sealed record ConfirmUploadCleanupCommand(Guid Id)
{
    public async Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.Connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE app.upload_session SET multipart_cleanup_pending = false
            WHERE id = @Id AND status = 'aborted' AND multipart_cleanup_pending
            """, new { Id }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows == 1;
    }
}
