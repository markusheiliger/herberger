using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Processing;

/// <summary>Queues notifications in the same database transaction as a Processing state change.</summary>
public interface IProcessingNotifications
{
    Task ManagerRevokedAsync(DbSession session, string recipient, string managerName, CancellationToken cancellationToken);

    Task JobFailedAsync(DbSession session, Job job, string recipient, CancellationToken cancellationToken);

    Task AnalysisSettledAsync(DbSession session, Guid analysisId, string? failureReason, CancellationToken cancellationToken);
}
