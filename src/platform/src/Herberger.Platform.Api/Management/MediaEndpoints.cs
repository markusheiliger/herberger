using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Persistence.Analyses;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Videos;
using Herberger.Platform.Processing.Media;
using Herberger.Platform.Processing.Workflows;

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
        group.MapDelete("/videos/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent);
        group.MapDelete("/artifacts/{id:guid}", DeleteArtifactAsync).Produces(StatusCodes.Status204NoContent);
        return group;
    }

    private static async Task<IResult> ListAsync([AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var result = await database.ReadAsync(s => new ListVideosQuery(page).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(ManagedVideoResponse.From));
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, HttpContext http, PlatformDatabase database, ObjectDeletions objectDeletions, AnalysisRequests analyses, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!ETags.TryGetExpectedVersion(http.Request, out var expected, out var problem))
        {
            return problem!;
        }

        IReadOnlyList<Guid> withdrawn = [];
        var (exists, deleted) = await database.WriteAsync(
            async s =>
            {
                if (await new GetVideoQuery(id, null).ExecuteAsync(s, cancellationToken).ConfigureAwait(false) is null)
                {
                    return (false, null);
                }

                var row = await new DeleteVideoCommand(id, time.GetUtcNow(), expected).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                if (row is not null)
                {
                    withdrawn = await AnalysisRequests.WithdrawAsync(s, WithdrawAnalysisCommand.ForVideo(id, time.GetUtcNow()), cancellationToken)
                        .ConfigureAwait(false);
                    var artifactKeys = await new DeleteVideoArtifactsCommand(id, time.GetUtcNow()).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);

                    // Queued with the deletion, so the objects go even when the store fails or the Platform stops afterwards. The
                    // playback key is always queued: an intake in flight may store it after this commit (FR-026).
                    // Derived results go with the video: the overlay artifact is a rendered copy of the footage.
                    var keys = new HashSet<string> { row.SourceKey, MediaIntakeWorkflow.PlaybackKey(id) };
                    if (row.PlaybackKey is not null)
                    {
                        keys.Add(row.PlaybackKey);
                    }

                    keys.UnionWith(artifactKeys);
                    await objectDeletions.QueueAsync(s, keys, cancellationToken).ConfigureAwait(false);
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

        await objectDeletions.TryDrainAsync(cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    /// <summary>Deletes an artifact and its stored object; an analysis still running is withdrawn (FR-026).</summary>
    private static async Task<IResult> DeleteArtifactAsync(
        Guid id, HttpContext http, PlatformDatabase database, ObjectDeletions objectDeletions, AnalysisRequests analyses, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!ETags.TryGetExpectedVersion(http.Request, out var expected, out var problem))
        {
            return problem!;
        }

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
                    await objectDeletions.QueueAsync(s, [row.ObjectKey], cancellationToken).ConfigureAwait(false);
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

        await objectDeletions.TryDrainAsync(cancellationToken).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}
