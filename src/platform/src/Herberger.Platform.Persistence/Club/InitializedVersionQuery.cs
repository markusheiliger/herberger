using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Club;

public sealed record BootstrapState(long? Version, string? FailedStep);

/// <summary>Reads the schema version for which one-shot startup completed, or the step that failed.</summary>
public sealed class InitializedVersionQuery
{
    public static Task<BootstrapState?> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<BootstrapState>(new CommandDefinition(
            SqlResource.For<InitializedVersionQuery>(), transaction: session.Transaction, cancellationToken: cancellationToken));
    }
}
