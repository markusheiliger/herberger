using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Recovery;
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

public sealed record MediaDeletionResponse(Guid Id, string Status, int TotalObjects, int RemainingObjects, bool Discovering)
{
    public static MediaDeletionResponse From(MediaDeletionProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return new(progress.Id, progress.Retrying ? "retrying" : progress.Discovering || progress.RemainingObjects != 0 ? "pending" : "completed",
            progress.TotalObjects, progress.RemainingObjects, progress.Discovering);
    }
}

/// <summary>Media administration (FR-026): list videos and delete one, removing its stored objects.</summary>
public static class MediaEndpoints
{
    public static RouteGroupBuilder MapMedia(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/videos", ListAsync).Produces<PageResponse<ManagedVideoResponse>>();
        group.MapDelete("/videos/{id:guid}", DeleteAsync).Produces<MediaDeletionResponse>(StatusCodes.Status202Accepted);
        group.MapDelete("/artifacts/{id:guid}", DeleteArtifactAsync).Produces<MediaDeletionResponse>(StatusCodes.Status202Accepted);
        group.MapGet("/media-deletions/{id:guid}", GetDeletionAsync).Produces<MediaDeletionResponse>();
        return group;
    }

    private static async Task<IResult> GetDeletionAsync(Guid id, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var progress = await database.ReadAsync(s => MediaCleanupQueue.GetProgressAsync(s, id, cancellationToken), cancellationToken).ConfigureAwait(false);
        return progress is null
            ? ProblemMapping.Problem(ProblemTypes.NotFound, "This deletion could not be found. Ask the Platform operator to check media cleanup.")
            : TypedResults.Ok(MediaDeletionResponse.From(progress));
    }

    private static async Task<IResult> ListAsync(Guid? matchId, Guid? videoId, [AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var result = await database.ReadAsync(s => new ListVideosQuery(matchId, page, videoId).ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(ManagedVideoResponse.From));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, Guid? operationId, HttpContext http, PlatformDatabase database, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!ETags.TryGetExpectedVersion(http.Request, out var expected, out var problem))
        {
            return problem!;
        }

        var (exists, deletion) = await database.WriteAsync<(bool Exists, MediaDeletionProgress? Deletion)>(
            async s =>
            {
                if (await new GetVideoQuery(id, null).ExecuteAsync(s, cancellationToken).ConfigureAwait(false) is null)
                {
                    return (false, null);
                }

                var now = time.GetUtcNow();
                var row = await new DeleteVideoCommand(id, now, expected).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                if (row is not null)
                {
                    await WithdrawAnalysisCommand.ForVideo(id, now).ExecuteAsync(s, cancellationToken)
                        .ConfigureAwait(false);
                    var keys = new[] { row.SourceKey, row.PlaybackKey, MediaIntakeWorkflow.PlaybackKey(id) }.OfType<string>();
                    var cleanup = await MediaCleanupQueue.EnqueueAsync(s, keys, now, cancellationToken, discovering: true, operationId: operationId)
                        .ConfigureAwait(false);
                    await new DeleteVideoArtifactsCommand(id, cleanup.Id, now).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                    return (true, cleanup);
                }

                return (true, null);
            },
            cancellationToken).ConfigureAwait(false);
        if (!exists)
        {
            return ProblemMapping.Problem(ProblemTypes.NotFound, "This video doesn't exist or was already deleted. Reload the list to see the current state.");
        }

        if (deletion is null)
        {
            return ETags.Stale();
        }

        return Accepted(deletion);
    }

    /// <summary>Deletes an artifact and its stored object; an analysis still running is withdrawn (FR-026).</summary>
    private static async Task<IResult> DeleteArtifactAsync(
        Guid id, Guid? operationId, HttpContext http, PlatformDatabase database, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!ETags.TryGetExpectedVersion(http.Request, out var expected, out var problem))
        {
            return problem!;
        }

        var (exists, deletion) = await database.WriteAsync<(bool Exists, MediaDeletionProgress? Deletion)>(
            async s =>
            {
                if (await new GetArtifactQuery(id, null).ExecuteAsync(s, cancellationToken).ConfigureAwait(false) is null)
                {
                    return (false, null);
                }

                var now = time.GetUtcNow();
                var row = await new DeleteArtifactCommand(id, now, expected).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                if (row is not null)
                {
                    await WithdrawAnalysisCommand.ForAnalysis(row.AnalysisId, now).ExecuteAsync(s, cancellationToken)
                        .ConfigureAwait(false);
                    return (true, await MediaCleanupQueue.EnqueueAsync(s, [row.ObjectKey], now, cancellationToken, operationId: operationId)
                        .ConfigureAwait(false));
                }

                return (true, null);
            },
            cancellationToken).ConfigureAwait(false);
        if (!exists)
        {
            return ProblemMapping.Problem(ProblemTypes.NotFound, "This artifact doesn't exist or was already deleted. Reload the list to see the current state.");
        }

        if (deletion is null)
        {
            return ETags.Stale();
        }

        return Accepted(deletion);
    }

    private static Accepted<MediaDeletionResponse> Accepted(MediaDeletionProgress progress) =>
        TypedResults.Accepted($"/api/management/v1/media-deletions/{progress.Id}", MediaDeletionResponse.From(progress));
}
