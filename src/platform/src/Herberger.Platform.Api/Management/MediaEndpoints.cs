using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Api.Routing;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.MediaDeletions;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Videos;
using Herberger.Platform.Processing.Workflows;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Herberger.Platform.Api.Management;

/// <summary>A video as administrators see it, with its match and team.</summary>
public sealed record ManagedVideoResponse(
    Guid Id, Guid MatchId, string MatchTitle, string TeamName, string OriginalFileName, string InspectionState, long SizeBytes, DateTimeOffset CreatedAt, int Version)
{
    public static ManagedVideoResponse From(VideoRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.MatchId, row.MatchTitle ?? string.Empty, row.TeamName ?? string.Empty, row.OriginalFileName, row.InspectionState,
            row.SizeBytes, row.CreatedAt, row.Version);
    }
}

/// <summary>Media administration (FR-026): list videos and delete one, removing its stored objects.</summary>
public static class MediaEndpoints
{
    public static RouteGroupBuilder MapMedia(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/videos", ListAsync).Produces<PageResponse<ManagedVideoResponse>>();
        group.MapDelete("/videos/{id:guid}", DeleteAsync).Produces(StatusCodes.Status202Accepted);
        group.MapDelete("/artifacts/{id:guid}", DeleteArtifactAsync).Produces(StatusCodes.Status202Accepted);
        group.MapGet("/media-deletions/{id:guid}", GetDeletionAsync).Produces<MediaDeletionStatus>();
        return group;
    }

    private static async Task<IResult> ListAsync(
        Guid? matchId, Guid? videoId, [AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var result = await database.ReadAsync(s => new ListVideosQuery(page, matchId, videoId).ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(ManagedVideoResponse.From));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, HttpContext http, PlatformDatabase database, AnalysisRequests analyses, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!ETags.TryGetExpectedVersion(http.Request, out var expected, out var problem))
        {
            return problem!;
        }

        IReadOnlyList<Guid> withdrawn = [];
        var receipt = new InsertMediaDeletionCommand(Ids.New(time), id, null, http.GetCurrentMember().Id, time.GetUtcNow());
        var (exists, deleted) = await database.WriteAsync(
            async s =>
            {
                if (await new GetVideoQuery(id, null).ExecuteAsync(s, cancellationToken).ConfigureAwait(false) is null)
                {
                    return (false, null);
                }

                var row = await new DeleteVideoCommand(id, receipt.RequestedAt, expected).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                if (row is not null)
                {
                    withdrawn = await AnalysisRequests.WithdrawAsync(s, WithdrawAnalysisCommand.ForVideo(id, receipt.RequestedAt), cancellationToken)
                        .ConfigureAwait(false);
                    await new DeleteVideoArtifactsCommand(id, receipt.RequestedAt).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                    await receipt.ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                }

                return (true, row);
            },
            cancellationToken).ConfigureAwait(false);
        await analyses.WakeAsync(withdrawn).ConfigureAwait(false);
        if (!exists)
        {
            return ProblemMapping.Problem(ProblemTypes.NotFound, "This video doesn't exist or was already deleted. Reload the list to see the current state.");
        }

        if (deleted is null)
        {
            return ETags.Stale();
        }

        return Accepted(receipt.Id);
    }

    /// <summary>Deletes an artifact and its stored object; an analysis still running is withdrawn (FR-026).</summary>
    private static async Task<IResult> DeleteArtifactAsync(
        Guid id, HttpContext http, PlatformDatabase database, AnalysisRequests analyses, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!ETags.TryGetExpectedVersion(http.Request, out var expected, out var problem))
        {
            return problem!;
        }

        IReadOnlyList<Guid> withdrawn = [];
        var receipt = new InsertMediaDeletionCommand(Ids.New(time), null, id, http.GetCurrentMember().Id, time.GetUtcNow());
        var (exists, deleted) = await database.WriteAsync(
            async s =>
            {
                if (await new GetArtifactQuery(id, null).ExecuteAsync(s, cancellationToken).ConfigureAwait(false) is null)
                {
                    return (false, null);
                }

                var row = await new DeleteArtifactCommand(id, receipt.RequestedAt, expected).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                if (row is not null)
                {
                    withdrawn = await AnalysisRequests.WithdrawAsync(s, WithdrawAnalysisCommand.ForAnalysis(row.AnalysisId, receipt.RequestedAt), cancellationToken)
                        .ConfigureAwait(false);
                    await receipt.ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                }

                return (true, row);
            },
            cancellationToken).ConfigureAwait(false);
        await analyses.WakeAsync(withdrawn).ConfigureAwait(false);
        if (!exists)
        {
            return ProblemMapping.Problem(ProblemTypes.NotFound, "This artifact doesn't exist or was already deleted. Reload the list to see the current state.");
        }

        if (deleted is null)
        {
            return ETags.Stale();
        }

        return Accepted(receipt.Id);
    }

    private static Accepted Accepted(Guid id) => TypedResults.Accepted($"{ApiRoutes.Management}/media-deletions/{id}");

    private static async Task<IResult> GetDeletionAsync(Guid id, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var receipt = await database.ReadAsync(s => new GetMediaDeletionQuery(id).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return receipt is null
            ? ProblemMapping.Problem(ProblemTypes.NotFound, "This cleanup operation could not be found. Check the address and try again.")
            : TypedResults.Ok(receipt);
    }
}
