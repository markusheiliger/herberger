using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Media;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Videos;
using Herberger.Platform.Processing.Workflows;

namespace Herberger.Platform.Api.Client;

public sealed record AnalysisRequestedResponse(Guid AnalysisId, string Stage);

public sealed record ArtifactResponse(Guid Id, string Kind, long SizeBytes)
{
    public static ArtifactResponse From(ArtifactRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.Kind, row.SizeBytes);
    }
}

/// <summary>An analysis's stage, when it last changed, why it failed and its results (FR-033).</summary>
public sealed record AnalysisResponse(
    Guid Id, Guid VideoId, string Stage, DateTimeOffset StageChangedAt, string? FailureReason, IReadOnlyList<ArtifactResponse> Artifacts)
{
    public static AnalysisResponse From(AnalysisRow row, IEnumerable<ArtifactRow> artifacts)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.VideoId, row.Stage, row.StageChangedAt, row.FailureReason, [.. artifacts.Where(a => a.AnalysisId == row.Id).Select(ArtifactResponse.From)]);
    }
}

/// <summary>
/// Analyses for coaches (contracts/client-api.md § Analyses): request one for an accepted video, follow its stage
/// and stream its artifacts through <see cref="MediaReadForwarder"/>. Only coaches of the team see them (FR-020).
/// </summary>
public static class AnalysesEndpoints
{
    public static RouteGroupBuilder MapClientAnalyses(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapPost("/videos/{videoId:guid}/analyses", RequestAsync).Produces<AnalysisRequestedResponse>(StatusCodes.Status202Accepted);
        group.MapGet("/matches/{matchId:guid}/analyses", ListAsync).Produces<PageResponse<AnalysisResponse>>();
        group.MapGet("/analyses/{analysisId:guid}", GetAsync).Produces<AnalysisResponse>();
        group.MapMethods("/artifacts/{artifactId:guid}", [HttpMethods.Get, HttpMethods.Head], StreamArtifactAsync)
            .Produces(StatusCodes.Status200OK, contentType: "application/json", additionalContentTypes: ["video/mp4"])
            .Produces(StatusCodes.Status206PartialContent, contentType: "application/json", additionalContentTypes: ["video/mp4"]);
        return group;
    }

    private static async Task<IResult> RequestAsync(
        Guid videoId, HttpContext http, PlatformDatabase database, AnalysisRequests analyses, CancellationToken cancellationToken)
    {
        var memberId = http.GetCurrentMember().Id;
        if (await database.ReadAsync(s => new GetVideoQuery(videoId, memberId).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false) is null)
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        var analysisId = await analyses.RequestAsync(videoId, memberId, cancellationToken).ConfigureAwait(false);
        if (analysisId is { } id)
        {
            return TypedResults.Accepted($"{Routing.ApiRoutes.Client}/analyses/{id}", new AnalysisRequestedResponse(id, "waiting"));
        }

        var video = await database.ReadAsync(s => new GetVideoQuery(videoId, memberId).ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        if (video is null)
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        return ProblemMapping.Problem(
            ProblemTypes.Conflict,
            video.InspectionState == EnumText.ToText(InspectionState.Rejected)
                ? "This video was rejected and can't be analysed. Check the rejection reason in the video details and upload a corrected file."
                : "The video must be accepted before it can be analysed. Check its inspection status before trying again.");
    }

    private static async Task<IResult> ListAsync(
        Guid matchId, [AsParameters] PageParameters paging, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        if (await TeamsMatchesEndpoints.VisibleMatchAsync(matchId, http, database, cancellationToken).ConfigureAwait(false) is null)
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        var (result, artifacts) = await database.ReadAsync(
            async s =>
            {
                var analyses = await new ListMatchAnalysesQuery(matchId, http.GetCurrentMember().Id, page).ExecuteAsync(s, cancellationToken)
                    .ConfigureAwait(false);
                var artifacts = await new ListAnalysisArtifactsQuery([.. analyses.Items.Select(a => a.Id)]).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                return (analyses, artifacts);
            },
            cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(row => AnalysisResponse.From(row, artifacts)));
    }

    private static async Task<IResult> GetAsync(Guid analysisId, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var memberId = http.GetCurrentMember().Id;
        var found = await LoadAsync(database, analysisId, memberId, cancellationToken).ConfigureAwait(false);
        return found is { } analysis
            ? TypedResults.Ok(AnalysisResponse.From(analysis.Row, analysis.Artifacts))
            : await Denials.NotFoundAsync(http).ConfigureAwait(false);
    }

    private static async Task<IResult> StreamArtifactAsync(
        Guid artifactId, HttpContext http, PlatformDatabase database, MediaReadForwarder forwarder, CancellationToken cancellationToken)
    {
        var memberId = http.GetCurrentMember().Id;
        var artifact = await database.ReadAsync(s => new GetArtifactQuery(artifactId, memberId).ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        return artifact is null
            ? await Denials.NotFoundAsync(http).ConfigureAwait(false)
            : await forwarder.ForwardAsync(http, artifact.ObjectKey).ConfigureAwait(false);
    }

    /// <summary>An analysis and its artifacts; with a member, only when they may see it.</summary>
    internal static Task<(AnalysisRow Row, IReadOnlyList<ArtifactRow> Artifacts)?> LoadAsync(
        PlatformDatabase database, Guid analysisId, Guid? memberId, CancellationToken cancellationToken) =>
        database.ReadAsync<(AnalysisRow, IReadOnlyList<ArtifactRow>)?>(
            async s =>
            {
                var row = await new GetAnalysisQuery(analysisId, memberId).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                return row is null
                    ? null
                    : (row, await new ListAnalysisArtifactsQuery([row.Id]).ExecuteAsync(s, cancellationToken).ConfigureAwait(false));
            },
            cancellationToken);
}
