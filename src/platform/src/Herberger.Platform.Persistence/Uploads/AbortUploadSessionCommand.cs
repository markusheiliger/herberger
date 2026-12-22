using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Aborts an open session. Returns the session when it was open, so the caller can abort the S3 multipart upload; otherwise null.</summary>
public sealed record AbortUploadSessionCommand(Guid Id, DateTimeOffset Now)
{
    public Task<UploadSessionRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<UploadSessionRow>(new CommandDefinition(
            SqlResource.For<AbortUploadSessionCommand>(),
            new { Id, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
