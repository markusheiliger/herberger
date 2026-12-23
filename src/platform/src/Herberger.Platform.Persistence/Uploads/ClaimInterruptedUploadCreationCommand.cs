using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Uploads;

/// <summary>Claims one expired creation for cleanup without waiting for a live creator.</summary>
public sealed record ClaimInterruptedUploadCreationCommand(DateTimeOffset Now)
{
    public Task<string?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            SqlResource.For<ClaimInterruptedUploadCreationCommand>(),
            new { Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
