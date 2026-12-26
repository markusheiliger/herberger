using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Reads only the session metadata needed to validate an outcome, without its multipart records.</summary>
public sealed record GetUploadMetadataQuery(Guid Id)
{
    public Task<UploadSessionRow?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<UploadSessionRow>(new CommandDefinition(
            SqlResource.For<GetUploadMetadataQuery>(), new { Id }, session.Transaction, cancellationToken: cancellationToken));
    }
}
