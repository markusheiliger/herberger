using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Recovery;

public static class AnalysisWorkflowSubmission
{
    public static Task<bool> LockPendingAsync(DbSession session, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(
            SqlResource.For(typeof(AnalysisWorkflowSubmission), nameof(LockPendingAsync)),
            new { id }, session.Transaction, cancellationToken: cancellationToken));
    }

    public static Task<string?> FindInstanceAsync(DbSession session, string reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            SqlResource.For(typeof(AnalysisWorkflowSubmission), nameof(FindInstanceAsync)),
            new { reference }, session.Transaction, cancellationToken: cancellationToken));
    }
}
