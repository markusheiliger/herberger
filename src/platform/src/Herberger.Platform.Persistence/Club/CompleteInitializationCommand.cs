using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Club;

/// <summary>Records successful stamp initialization without changing an up-to-date stamp.</summary>
public sealed record CompleteInitializationCommand(long Version)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<CompleteInitializationCommand>(), new { Version }, session.Transaction, cancellationToken: cancellationToken));
    }
}
