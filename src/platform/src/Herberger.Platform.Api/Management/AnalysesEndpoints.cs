using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Api.Management;

public sealed record ManagedArtifactResponse(Guid Id, string Kind, long SizeBytes, DateTimeOffset CreatedAt, int Version)
{
    public static ManagedArtifactResponse From(ArtifactRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.Kind, row.SizeBytes, row.CreatedAt, row.Version);
    }
}

/// <summary>An analysis as administrators see it: where it stands, for which video, and its results (FR-011, FR-033).</summary>
public sealed record ManagedAnalysisResponse(
    Guid Id,
    Guid VideoId,
    string VideoFileName,
    Guid MatchId,
    string MatchTitle,
    string TeamName,
    string RequestedByName,
    string Stage,
    DateTimeOffset StageChangedAt,
    string? FailureReason,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ManagedArtifactResponse> Artifacts)
{
    public static ManagedAnalysisResponse From(AnalysisRow row, IEnumerable<ArtifactRow> artifacts)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(
            row.Id, row.VideoId, row.VideoFileName, row.MatchId, row.MatchTitle, row.TeamName, row.RequestedByName, row.Stage, row.StageChangedAt,
            row.FailureReason, row.CreatedAt, [.. artifacts.Where(a => a.AnalysisId == row.Id).Select(ManagedArtifactResponse.From)]);
    }
}

/// <summary>Club-wide processing status for administrators (contracts/management-api.md, FR-011, FR-033).</summary>
public static class AnalysesEndpoints
{
    private static readonly string[] _stages = [.. Enum.GetValues<AnalysisStage>().Select(EnumText.ToText)];

    public static RouteGroupBuilder MapAnalyses(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/analyses", ListAsync).Produces<PageResponse<ManagedAnalysisResponse>>();
        group.MapGet("/analyses/{id:guid}", GetAsync).Produces<ManagedAnalysisResponse>();
        return group;
    }

    private static async Task<IResult> ListAsync(
        string? stage, [AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (stage is not null && !_stages.Contains(stage, StringComparer.Ordinal))
        {
            return FieldErrors.ForField("stage", "Use waiting, detecting, rendering, completed, failed or withdrawn.");
        }

        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var (result, artifacts) = await database.ReadAsync(
            async s =>
            {
                var analyses = await new ListAnalysesByStageQuery(stage, page).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                var artifacts = await new ListAnalysisArtifactsQuery([.. analyses.Items.Select(a => a.Id)]).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                return (analyses, artifacts);
            },
            cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(row => ManagedAnalysisResponse.From(row, artifacts)));
    }

    private static async Task<IResult> GetAsync(Guid id, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var found = await Client.AnalysesEndpoints.LoadAsync(database, id, null, cancellationToken).ConfigureAwait(false);
        return found is { } analysis
            ? TypedResults.Ok(ManagedAnalysisResponse.From(analysis.Row, analysis.Artifacts))
            : ProblemMapping.Problem(ProblemTypes.NotFound, "This analysis doesn't exist. Reload the list to see the current state.");
    }
}
