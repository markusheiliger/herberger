using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Api.Routing;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Persistence.Videos;
using Herberger.Platform.Processing.Media;
using Herberger.Platform.Processing.Workflows;

namespace Herberger.Platform.Api.Management;

public sealed record MediaDeletionResponse(Guid Id, bool Complete);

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
        group.MapDelete("/videos/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .Produces<MediaDeletionResponse>(StatusCodes.Status202Accepted);
        group.MapDelete("/artifacts/{id:guid}", DeleteArtifactAsync).Produces(StatusCodes.Status204NoContent)
            .Produces<MediaDeletionResponse>(StatusCodes.Status202Accepted);
        group.MapGet("/media-deletions/{id:guid}", GetDeletionAsync).Produces<MediaDeletionResponse>();
        return group;
    }

    private static async Task<IResult> ListAsync(
        [AsParameters] PageParameters paging, string? matchId, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        Guid? match = null;
        if (matchId is not null)
        {
            if (!Guid.TryParse(matchId, out var id))
            {
                return FieldErrors.ForField("matchId", "Use a valid match ID.");
            }

            match = id;
        }

        var result = await database.ReadAsync(s => new ListVideosQuery(page, match).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(ManagedVideoResponse.From));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, HttpContext http, PlatformDatabase database, MediaCleanup cleanup, AnalysisRequests analyses, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!ETags.TryGetExpectedVersion(http.Request, out var expected, out var problem))
        {
            return problem!;
        }

        var now = time.GetUtcNow();
        var deletionId = Guid.NewGuid();
        IReadOnlyList<Guid> withdrawn = [];
        string[] keys = [];
        var (exists, deleted) = await database.WriteAsync(
            async s =>
            {
                if (await new GetVideoQuery(id, null).ExecuteAsync(s, cancellationToken).ConfigureAwait(false) is null)
                {
                    return (false, null);
                }

                var row = await new DeleteVideoCommand(id, now, expected).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                if (row is not null)
                {
                    withdrawn = await AnalysisRequests.WithdrawAsync(s, WithdrawAnalysisCommand.ForVideo(id, now), cancellationToken)
                        .ConfigureAwait(false);
                    var artifactKeys = await new DeleteVideoArtifactsCommand(id, now).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                    var uploadKeys = await new ListUnregisteredArtifactKeysQuery(id, null).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                    keys = [row.SourceKey, row.PlaybackKey ?? MediaIntakeWorkflow.PlaybackKey(id), .. artifactKeys, .. uploadKeys];
                    await PendingMediaCleanup.TrackDeletionAsync(s, deletionId, keys, cancellationToken).ConfigureAwait(false);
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

        return await FinishDeletionAsync(deletionId, keys, cleanup, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes an artifact and its stored object; an analysis still running is withdrawn (FR-026).</summary>
    private static async Task<IResult> DeleteArtifactAsync(
        Guid id, HttpContext http, PlatformDatabase database, MediaCleanup cleanup, AnalysisRequests analyses, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!ETags.TryGetExpectedVersion(http.Request, out var expected, out var problem))
        {
            return problem!;
        }

        var deletionId = Guid.NewGuid();
        IReadOnlyList<Guid> withdrawn = [];
        var (exists, deleted) = await database.WriteAsync(
            async s =>
            {
                if (await new GetArtifactQuery(id, null).ExecuteAsync(s, cancellationToken).ConfigureAwait(false) is null)
                {
                    return (false, null);
                }

                var row = await new DeleteArtifactCommand(id, time.GetUtcNow(), expected).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                if (row is not null)
                {
                    withdrawn = await AnalysisRequests.WithdrawAsync(s, WithdrawAnalysisCommand.ForAnalysis(row.AnalysisId, time.GetUtcNow()), cancellationToken)
                        .ConfigureAwait(false);
                    await PendingMediaCleanup.TrackDeletionAsync(s, deletionId, [row.ObjectKey], cancellationToken).ConfigureAwait(false);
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

        return await FinishDeletionAsync(deletionId, [deleted.ObjectKey], cleanup, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IResult> FinishDeletionAsync(Guid id, string[] keys, MediaCleanup cleanup, CancellationToken cancellationToken)
    {
        await cleanup.RemoveAsync(keys, cancellationToken).ConfigureAwait(false);
        return await cleanup.IsCompleteAsync(id, cancellationToken).ConfigureAwait(false) == true
            ? TypedResults.NoContent()
            : TypedResults.Accepted(new Uri($"{ApiRoutes.Management}/media-deletions/{id}", UriKind.Relative), new MediaDeletionResponse(id, false));
    }

    private static async Task<IResult> GetDeletionAsync(Guid id, MediaCleanup cleanup, CancellationToken cancellationToken) =>
        await cleanup.IsCompleteAsync(id, cancellationToken).ConfigureAwait(false) is { } complete
            ? TypedResults.Ok(new MediaDeletionResponse(id, complete))
            : ProblemMapping.Problem(ProblemTypes.NotFound, "This media deletion does not exist.");
}
