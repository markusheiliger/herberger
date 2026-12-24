using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Videos;

/// <summary>Locks a pending video against deletion or inspection until the caller commits.</summary>
public static class LockPendingVideoQuery
{
    public static Task<bool> ExecuteAsync(DbSession session, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM app.video WHERE id = @id AND deleted_at IS NULL AND inspection_state = 'pending' FOR UPDATE)",
            new { id }, session.Transaction, cancellationToken: cancellationToken));
    }
}
