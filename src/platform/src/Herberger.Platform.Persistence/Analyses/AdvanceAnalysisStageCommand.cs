using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Analyses;

/// <summary>Moves an analysis to a stage when it is in one of the allowed source stages (data-model.md Analysis.stage), updating Analysis.stage_changed_at only when the stage changes. Returns false when it wasn't in a source stage.</summary>
public sealed record AdvanceAnalysisStageCommand(Guid Id, string[] From, string Stage, string? FailureReason, DateTimeOffset Now)
{
    public Task<bool> ExecuteAsync(DbSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Connection.QuerySingleAsync<bool>(new CommandDefinition(
            SqlResource.For<AdvanceAnalysisStageCommand>(),
            new { Id, From, Stage, FailureReason, Now },
            session.Transaction,
            cancellationToken: cancellationToken));
    }
}
