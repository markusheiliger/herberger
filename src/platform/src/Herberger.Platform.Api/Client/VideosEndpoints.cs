using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.Api.Configuration;
using Herberger.Platform.Api.Hosting;
using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Media;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Api.Uploads;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Persistence.Videos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Api.Client;

/// <summary>
/// Video uploads, video details and playback for coaches (contracts/client-api.md § Videos). Uploads use upload
/// sessions (research R5); playback streams through <see cref="MediaReadForwarder"/> and returns 409 until the
/// video is accepted (FR-023, FR-025).
/// </summary>
public static class VideosEndpoints
{
    private const string Uploads = "/matches/{matchId:guid}/videos/uploads";

    public static RouteGroupBuilder MapClientVideos(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapPost(Uploads, CreateUploadAsync).Produces<UploadCreatedResponse>(StatusCodes.Status201Created);
        group.MapPut(Uploads + "/{uploadId:guid}/parts/{partNumber:int}", PutPartAsync)
            .WithBinaryRequestBody()
            .Produces(StatusCodes.Status204NoContent)
            .WithMetadata(new RequestSizeLimitAttribute(UploadSessionService.MaxPartSize));
        group.MapGet(Uploads + "/{uploadId:guid}", GetUploadAsync).Produces<UploadProgressResponse>();
        group.MapPost(Uploads + "/{uploadId:guid}/complete", CompleteUploadAsync).Produces<VideoUploadCompletedResponse>(StatusCodes.Status202Accepted);
        group.MapDelete(Uploads + "/{uploadId:guid}", CancelUploadAsync).Produces(StatusCodes.Status204NoContent);
        group.MapGet("/matches/{matchId:guid}/videos", ListVideosAsync).Produces<PageResponse<VideoResponse>>();
        group.MapGet("/videos/{videoId:guid}", GetVideoAsync).Produces<VideoResponse>();
        group.MapMethods("/videos/{videoId:guid}/playback", [HttpMethods.Get, HttpMethods.Head], PlaybackAsync)
            .Produces(StatusCodes.Status200OK, contentType: "video/mp4")
            .Produces(StatusCodes.Status206PartialContent, contentType: "video/mp4");
        return group;
    }

    private static async Task<IResult> CreateUploadAsync(
        Guid matchId, UploadCreateRequest request, HttpContext http, PlatformDatabase database, UploadSessionService uploads,
        IOptions<HerbergerOptions> options, CancellationToken cancellationToken)
    {
        if (await TeamsMatchesEndpoints.VisibleMatchAsync(matchId, http, database, cancellationToken).ConfigureAwait(false) is null)
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        var owner = new UploadOwner(http.GetCurrentMember().Id, null);
        var (session, problem) = await uploads.CreateAsync(
            UploadPurpose.Video, owner, matchId, request, options.Value.Media.MaxSizeBytes, cancellationToken,
            AuthorizeUploadWrite(matchId, http, cancellationToken))
            .ConfigureAwait(false);
        if (problem is not null)
        {
            return problem;
        }

        return TypedResults.Created(
            new Uri($"{Routing.ApiRoutes.Client}/matches/{matchId}/videos/uploads/{session!.Id}", UriKind.Relative),
            new UploadCreatedResponse(session.Id, session.PartSize, session.PartCount));
    }

    private static async Task<IResult> PutPartAsync(
        Guid matchId, Guid uploadId, int partNumber, HttpContext http, PlatformDatabase database, UploadSessionService uploads, CancellationToken cancellationToken)
    {
        var owned = await OwnedUploadAsync(matchId, uploadId, http, database, uploads, cancellationToken).ConfigureAwait(false);
        if (owned is null)
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        return await uploads.PutPartAsync(
            owned.Value.Session, partNumber, http.Request, cancellationToken, AuthorizeUploadWrite(matchId, http, cancellationToken)).ConfigureAwait(false)
            ?? TypedResults.NoContent();
    }

    private static async Task<IResult> GetUploadAsync(
        Guid matchId, Guid uploadId, HttpContext http, PlatformDatabase database, UploadSessionService uploads, CancellationToken cancellationToken)
    {
        var owned = await OwnedUploadAsync(matchId, uploadId, http, database, uploads, cancellationToken).ConfigureAwait(false);
        return owned is { } found
            ? TypedResults.Ok(UploadProgressResponse.From(found.Session, found.Parts))
            : await Denials.NotFoundAsync(http).ConfigureAwait(false);
    }

    private static async Task<IResult> CompleteUploadAsync(
        Guid matchId, Guid uploadId, HttpContext http, PlatformDatabase database, UploadSessionService uploads, TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (await OwnedUploadAsync(matchId, uploadId, http, database, uploads, cancellationToken).ConfigureAwait(false) is null)
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        var memberId = http.GetCurrentMember().Id;
        var completion = await uploads.CompleteAsync(
            uploadId,
            async (session, upload, videoId) =>
            {
                var video = new Video
                {
                    Id = videoId,
                    MatchId = matchId,
                    UploadedBy = memberId,
                    OriginalFileName = upload.FileName,
                    SourceKey = upload.TargetKey,
                    SizeBytes = upload.DeclaredSize,
                    CreatedAt = time.GetUtcNow(),
                };
                await new CreateVideoCommand(video).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken,
            AuthorizeUploadWrite(matchId, http, cancellationToken)).ConfigureAwait(false);
        if (completion.AccessLost)
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        if (completion.Problem is not null)
        {
            return completion.Problem;
        }

        var videoId = completion.ResultId!.Value;
        return TypedResults.Accepted(
            $"{Routing.ApiRoutes.Client}/videos/{videoId}",
            new VideoUploadCompletedResponse(videoId, EnumText.ToText(InspectionState.Pending)));
    }

    private static async Task<IResult> CancelUploadAsync(
        Guid matchId, Guid uploadId, HttpContext http, PlatformDatabase database, UploadSessionService uploads, CancellationToken cancellationToken)
    {
        var owned = await OwnedUploadAsync(matchId, uploadId, http, database, uploads, cancellationToken).ConfigureAwait(false);
        if (owned is null)
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        return await uploads.AbortAsync(owned.Value.Session, cancellationToken, AuthorizeUploadWrite(matchId, http, cancellationToken))
            .ConfigureAwait(false) ?? TypedResults.NoContent();
    }

    private static async Task<IResult> ListVideosAsync(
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

        var memberId = http.GetCurrentMember().Id;
        var result = await database.ReadAsync(s => new ListMatchVideosQuery(matchId, memberId, page).ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(VideoResponse.From));
    }

    private static async Task<IResult> GetVideoAsync(Guid videoId, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var video = await VisibleVideoAsync(videoId, http, database, cancellationToken).ConfigureAwait(false);
        return video is null ? await Denials.NotFoundAsync(http).ConfigureAwait(false) : TypedResults.Ok(VideoResponse.From(video));
    }

    private static async Task<IResult> PlaybackAsync(
        Guid videoId, HttpContext http, PlatformDatabase database, MediaReadForwarder forwarder, CancellationToken cancellationToken)
    {
        var video = await VisibleVideoAsync(videoId, http, database, cancellationToken).ConfigureAwait(false);
        if (video is null)
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        if (video.PlaybackKey is null || video.InspectionState != EnumText.ToText(InspectionState.Accepted))
        {
            return ProblemMapping.Problem(
                ProblemTypes.Conflict,
                video.InspectionState == EnumText.ToText(InspectionState.Rejected)
                    ? "This video was rejected and can't be played. Check the rejection reason."
                    : "This video is still being inspected. Try again in a moment.");
        }

        return await forwarder.ForwardAsync(http, video.PlaybackKey).ConfigureAwait(false);
    }

    private static Task<VideoRow?> VisibleVideoAsync(Guid videoId, HttpContext http, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var memberId = http.GetCurrentMember().Id;
        return database.ReadAsync(s => new GetVideoQuery(videoId, memberId).ExecuteAsync(s, cancellationToken), cancellationToken);
    }

    /// <summary>The upload when the match is visible to the member and the member owns this video upload of that match.</summary>
    private static async Task<(UploadSessionRow Session, IReadOnlyList<UploadPartRow> Parts)?> OwnedUploadAsync(
        Guid matchId, Guid uploadId, HttpContext http, PlatformDatabase database, UploadSessionService uploads, CancellationToken cancellationToken)
    {
        if (await TeamsMatchesEndpoints.VisibleMatchAsync(matchId, http, database, cancellationToken).ConfigureAwait(false) is null)
        {
            return null;
        }

        var found = await uploads.GetAsync(uploadId, cancellationToken).ConfigureAwait(false);
        return found is { } upload && IsOwnedVideoUpload(upload.Session, matchId, http.GetCurrentMember().Id) ? upload : null;
    }

    private static bool IsOwnedVideoUpload(UploadSessionRow upload, Guid matchId, Guid memberId) =>
        upload.Purpose == EnumText.ToText(UploadPurpose.Video) && upload.MatchId == matchId && upload.OwnerMemberId == memberId;

    private static UploadWriteAuthorization AuthorizeUploadWrite(Guid matchId, HttpContext http, CancellationToken cancellationToken)
    {
        var member = http.GetCurrentMember();
        return (session, upload) => IsOwnedVideoUpload(upload, matchId, member.Id)
            ? CreateVideoCommand.AuthorizeAsync(session, matchId, member.Id, member.SecurityStamp, cancellationToken)
            : Task.FromResult(false);
    }
}
