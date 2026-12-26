using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Aborts an open session and durably marks it for object-store cleanup.</summary>
public sealed record AbortUploadSessionCommand(Guid Id, DateTimeOffset Now)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleAsync<bool>(new CommandDefinition(
            SqlResource.For<AbortUploadSessionCommand>(),
            new { Id, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
