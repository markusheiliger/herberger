using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Loads an upload session and the parts received so far, in part order.</summary>
public sealed record GetUploadSessionQuery(Guid Id)
{
    public async Task LockAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        await session.Connection.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            "SELECT id FROM app.upload_session WHERE id = @Id FOR UPDATE",
            new { Id }, session.Transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<(UploadSessionRow Session, IReadOnlyList<UploadPartRow> Parts)?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var results = await session.Connection.QueryMultipleAsync(new CommandDefinition(
            SqlResource.For<GetUploadSessionQuery>(),
            new { Id },
            session.Transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        var upload = await results.ReadSingleOrDefaultAsync<UploadSessionRow>().ConfigureAwait(false);
        var parts = (await results.ReadAsync<UploadPartRow>().ConfigureAwait(false)).AsList();
        return upload is null ? null : (upload, parts);
    }
}
