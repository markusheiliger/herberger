using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Aborts an eligible session and returns any object-store cleanup still due for it.</summary>
public sealed record AbortUploadSessionCommand(Guid Id, DateTimeOffset Now, DateTimeOffset? InactiveSince)
{
    public Task<UploadSessionRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<UploadSessionRow>(new CommandDefinition(
            SqlResource.For<AbortUploadSessionCommand>(),
            new { Id, Now, InactiveSince },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
