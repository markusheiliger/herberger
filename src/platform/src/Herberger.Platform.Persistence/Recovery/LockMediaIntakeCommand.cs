using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

/// <summary>Serializes starting the media intake of one video until the caller's transaction ends, so two starts cannot both find none.</summary>
public sealed record LockMediaIntakeCommand(Guid VideoId)
{
    public Task ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.ExecuteAsync(new CommandDefinition(
            SqlResource.For<LockMediaIntakeCommand>(),
            new { VideoId },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
