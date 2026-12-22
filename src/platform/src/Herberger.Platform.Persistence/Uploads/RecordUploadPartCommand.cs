using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Records a received part of an open session, replacing an earlier copy of the same part, and marks the session active. Returns false when the session is no longer open.</summary>
public sealed record RecordUploadPartCommand(Guid SessionId, int PartNumber, string Etag, long SizeBytes, DateTimeOffset Now)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleAsync<bool>(new CommandDefinition(
            SqlResource.For<RecordUploadPartCommand>(),
            new { SessionId, PartNumber, Etag, SizeBytes, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
