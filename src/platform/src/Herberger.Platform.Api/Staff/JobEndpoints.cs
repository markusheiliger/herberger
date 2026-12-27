using System.Text.Json;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.Api.Configuration;
using Herberger.Platform.Api.Hosting;
using Herberger.Platform.Api.Media;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Api.Routing;
using Herberger.Platform.Api.Uploads;
using Herberger.Platform.Domain.Authorization;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Herberger.Platform.Persistence.Uploads;
using Herberger.Platform.Processing.Jobs;
using Herberger.Platform.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Api.Staff;

public sealed record JobInputResponse(Guid InputId, string Kind, string ContentType, long SizeBytes);

public sealed record ResourceNeedsResponse(decimal CpuCores, int MemoryMib, bool RequiresGpu);

public sealed record JobDescriptorResponse(
    Guid JobId, string Kind, int AttemptNumber, DateTimeOffset ClaimExpiresAt, IReadOnlyList<JobInputResponse> Inputs, ResourceNeedsResponse ResourceNeeds);

public sealed record ProgressRequest(int? Percent, string? Message);

public sealed record ProgressResponse(DateTimeOffset ClaimExpiresAt);

public sealed record ArtifactUploadCreateRequest(string? FileName, long? SizeBytes, string? ContentType, string? Kind);

public sealed record OutcomeRequest(string? Result, IReadOnlyList<Guid>? ArtifactUploadIds, string? FailureReason, bool? ResourceNeedsUnmet);

/// <summary>The stored outcome of an attempt; a repeated report returns it unchanged (FR-031).</summary>
public sealed record OutcomeResponse(string Result, IReadOnlyList<Guid> ArtifactUploadIds, string? FailureReason, bool ResourceNeedsUnmet, DateTimeOffset ReportedAt);

internal sealed class JobOutcomeReplayMetadata;

/// <summary>
/// The Staff SDK's endpoints for one job attempt (contracts/staff-api.md § Job endpoints). The job is identified by
/// the credential alone; paths never name a job, so a container can't reach another job's data (User Story 5
/// scenario 5, FR-029).
/// </summary>
public static partial class JobEndpoints
{
    private const string Uploads = "/artifacts/uploads";
    private const int MaxOutcomeBytes = 16 * 1024;

    private static readonly JsonSerializerOptions _payloadJson = new(JsonSerializerDefaults.Web);

    public static RouteGroupBuilder MapJobEndpoints(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.RequireAuthorization(Policies.JobCredential);
        group.MapGet(string.Empty, DescribeAsync)
            .Produces<JobDescriptorResponse>()
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        group.MapMethods("/inputs/{inputId:guid}", [HttpMethods.Get, HttpMethods.Head], ReadInputAsync)
            .Produces(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .Produces(StatusCodes.Status206PartialContent, contentType: "application/octet-stream");
        group.MapPost("/progress", ProgressAsync).Produces<ProgressResponse>();
        group.MapPost(Uploads, CreateUploadAsync).Produces<UploadCreatedResponse>(StatusCodes.Status201Created);
        group.MapPut(Uploads + "/{uploadId:guid}/parts/{partNumber:int}", PutPartAsync)
            .WithBinaryRequestBody()
            .Produces(StatusCodes.Status204NoContent)
            .WithMetadata(new RequestSizeLimitAttribute(UploadSessionService.MaxPartSize));
        group.MapGet(Uploads + "/{uploadId:guid}", GetUploadAsync).Produces<UploadProgressResponse>();
        group.MapPost(Uploads + "/{uploadId:guid}/complete", CompleteUploadAsync).Produces<UploadProgressResponse>();
        group.MapDelete(Uploads + "/{uploadId:guid}", CancelUploadAsync).Produces(StatusCodes.Status204NoContent);
        group.MapPost("/outcome", ReportOutcomeAsync)
            .WithMetadata(new JobOutcomeReplayMetadata())
            .Accepts<OutcomeRequest>("application/json")
            .Produces<OutcomeResponse>();
        return group;
    }

    private static async Task<IResult> DescribeAsync(
        HttpContext http, PlatformDatabase database, ObjectStore objectStore, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        var attempt = http.GetCurrentAttempt();
        var (job, inputs) = await database.ReadAsync(
            async s => (
                await new GetJobQuery(attempt.JobId).ExecuteAsync(s, cancellationToken).ConfigureAwait(false),
                await new ListJobInputsQuery(attempt.JobId).ExecuteAsync(s, cancellationToken).ConfigureAwait(false)),
            cancellationToken).ConfigureAwait(false);
        var described = new List<JobInputResponse>(inputs.Count);
        foreach (var input in inputs)
        {
            long? size;
            try
            {
                size = input.SizeBytes
                    ?? (await objectStore.GetInfoAsync(input.ObjectKey, cancellationToken).ConfigureAwait(false))?.SizeBytes;
            }
            catch (TimeoutException)
            {
                return MetadataUnavailable(http, loggerFactory, "object-store metadata lookup exceeded its deadline", cancellationToken);
            }
            catch (Exception ex)
            {
                throw StorageRequestException.Sanitize("Job input metadata lookup", ex, cancellationToken);
            }

            if (size is null)
            {
                return MetadataUnavailable(http, loggerFactory, "job input metadata is missing", cancellationToken);
            }

            described.Add(new JobInputResponse(input.InputId, input.Kind, input.ContentType, size.Value));
        }

        return TypedResults.Ok(new JobDescriptorResponse(
            attempt.JobId,
            attempt.JobKind,
            attempt.AttemptNumber,
            attempt.ClaimExpiresAt,
            described,
            new ResourceNeedsResponse(job!.RequiredCpuCores, job.RequiredMemoryMib, job.RequiresGpu)));
    }

    private static IResult MetadataUnavailable(HttpContext http, ILoggerFactory loggerFactory, string reason, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LogMetadataUnavailable(loggerFactory.CreateLogger(typeof(JobEndpoints).FullName!), reason);
        http.Response.Headers.RetryAfter = "5";
        return ProblemMapping.Problem(ProblemTypes.DependencyUnavailable, "The job input metadata is unavailable. Try again in a moment.");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Staff job descriptor is unavailable: {Reason}")]
    private static partial void LogMetadataUnavailable(ILogger logger, string reason);

    private static async Task<IResult> ReadInputAsync(
        Guid inputId, HttpContext http, PlatformDatabase database, MediaReadForwarder forwarder, CancellationToken cancellationToken)
    {
        var attempt = http.GetCurrentAttempt();
        var inputs = await database.ReadAsync(s => new ListJobInputsQuery(attempt.JobId).ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        var input = inputs.FirstOrDefault(i => i.InputId == inputId);
        return input is null
            ? await Denials.NotFoundAsync(http).ConfigureAwait(false)
            : await forwarder.ForwardAsync(http, input.ObjectKey).ConfigureAwait(false);
    }

    private static async Task<IResult> ProgressAsync(ProgressRequest request, HttpContext http, JobCoordinator coordinator, CancellationToken cancellationToken)
    {
        if (request.Percent is < 0 or > 100)
        {
            return Management.FieldErrors.ForField("percent", "Report progress between 0 and 100.");
        }

        var expiresAt = await coordinator.ReportProgressAsync(http.GetCurrentAttempt().Id, (short?)request.Percent, cancellationToken).ConfigureAwait(false);
        return expiresAt is null ? Denials.InactiveJobClaim() : TypedResults.Ok(new ProgressResponse(expiresAt.Value));
    }

    private static async Task<IResult> CreateUploadAsync(
        ArtifactUploadCreateRequest request, HttpContext http, UploadSessionService uploads, IOptions<HerbergerOptions> options, CancellationToken cancellationToken)
    {
        var attempt = http.GetCurrentAttempt();
        var expectedKind = Job.ArtifactKindOf(EnumText.Parse<JobKind>(attempt.JobKind));
        if (!string.Equals(request.Kind, expectedKind, StringComparison.Ordinal))
        {
            return Management.FieldErrors.ForField("kind", $"This job produces {expectedKind}. Set kind to {expectedKind} and try again.");
        }

        var expectedContentType = Job.ArtifactContentTypeOf(expectedKind);
        if (!string.Equals(request.ContentType, expectedContentType, StringComparison.OrdinalIgnoreCase))
        {
            return Management.FieldErrors.ForField("contentType", $"Upload {expectedKind} as {expectedContentType}.");
        }

        var (session, problem) = await uploads.CreateAsync(
            UploadPurpose.Artifact,
            new UploadOwner(null, attempt.Id),
            null,
            new UploadCreateRequest(request.FileName, request.SizeBytes, request.ContentType),
            options.Value.Media.MaxSizeBytes,
            cancellationToken).ConfigureAwait(false);
        return problem ?? TypedResults.Created(
            new Uri($"{ApiRoutes.StaffJob}{Uploads}/{session!.Id}", UriKind.Relative),
            new UploadCreatedResponse(session.Id, session.PartSize, session.PartCount));
    }

    private static async Task<IResult> PutPartAsync(Guid uploadId, int partNumber, HttpContext http, UploadSessionService uploads, CancellationToken cancellationToken)
    {
        var owned = await OwnedUploadAsync(uploadId, http, uploads, cancellationToken).ConfigureAwait(false);
        return owned is null
            ? await Denials.NotFoundAsync(http).ConfigureAwait(false)
            : await uploads.PutPartAsync(owned.Value.Session, partNumber, http.Request, cancellationToken).ConfigureAwait(false) ?? TypedResults.NoContent();
    }

    private static async Task<IResult> GetUploadAsync(Guid uploadId, HttpContext http, UploadSessionService uploads, CancellationToken cancellationToken)
    {
        var owned = await OwnedUploadAsync(uploadId, http, uploads, cancellationToken).ConfigureAwait(false);
        return owned is { } found
            ? TypedResults.Ok(UploadProgressResponse.From(found.Session, found.Parts))
            : await Denials.NotFoundAsync(http).ConfigureAwait(false);
    }

    private static async Task<IResult> CompleteUploadAsync(Guid uploadId, HttpContext http, UploadSessionService uploads, CancellationToken cancellationToken)
    {
        if (await OwnedUploadAsync(uploadId, http, uploads, cancellationToken).ConfigureAwait(false) is null)
        {
            return await Denials.NotFoundAsync(http).ConfigureAwait(false);
        }

        // Take the progress snapshot under the same claim guard as completion, including replays.
        var completion = await uploads.CompleteAsync(uploadId, (_, _, _) => Task.CompletedTask, cancellationToken).ConfigureAwait(false);
        if (completion.Problem is not null)
        {
            return completion.Problem;
        }

        return TypedResults.Ok(completion.Progress ?? throw new InvalidOperationException("A completed Staff upload must have progress."));
    }

    private static async Task<IResult> CancelUploadAsync(Guid uploadId, HttpContext http, UploadSessionService uploads, CancellationToken cancellationToken)
    {
        var owned = await OwnedUploadAsync(uploadId, http, uploads, cancellationToken).ConfigureAwait(false);
        return owned is null
            ? await Denials.NotFoundAsync(http).ConfigureAwait(false)
            : await uploads.AbortAsync(owned.Value.Session, cancellationToken).ConfigureAwait(false) ?? TypedResults.NoContent();
    }

    private static async Task<IResult> ReportOutcomeAsync(
        HttpContext http, PlatformDatabase database, JobCoordinator coordinator, AccessDenialRecorder denials, CancellationToken cancellationToken)
    {
        var attempt = http.GetCurrentAttempt();
        if (attempt.EndedAt is not null)
        {
            return Stored(attempt.OutcomePayload);
        }

        var (request, problem) = await ReadOutcomeAsync(http.Request, cancellationToken).ConfigureAwait(false);
        if (problem is not null)
        {
            return await RejectAsync(problem).ConfigureAwait(false);
        }

        if (request is null)
        {
            return await RejectAsync(Management.FieldErrors.ForField("body", "Send a JSON outcome report.")).ConfigureAwait(false);
        }

        if (request.Result is not ("succeeded" or "failed"))
        {
            return await RejectAsync(Management.FieldErrors.ForField("result", "Report succeeded or failed.")).ConfigureAwait(false);
        }

        var unmet = request.ResourceNeedsUnmet ?? false;
        var result = JobAttempt.ResultOf(request.Result == "succeeded", unmet);
        var uploadIds = request.ArtifactUploadIds ?? [];
        var artifactKind = Job.ArtifactKindOf(EnumText.Parse<JobKind>(attempt.JobKind));
        if (uploadIds.Count > 1)
        {
            return await RejectAsync(ProblemMapping.Problem(ProblemTypes.Conflict, "Report at most one artifact upload for this attempt."))
                .ConfigureAwait(false);
        }

        if (result == AttemptResult.Succeeded && uploadIds.Count != 1)
        {
            return await RejectAsync(ProblemMapping.Problem(ProblemTypes.Conflict, $"Complete and report exactly one {artifactKind} upload before reporting success."))
                .ConfigureAwait(false);
        }

        var expectedContentType = Job.ArtifactContentTypeOf(artifactKind);
        foreach (var uploadId in uploadIds)
        {
            var upload = await database.ReadAsync(
                session => new GetUploadMetadataQuery(uploadId).ExecuteAsync(session, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (upload is null
                || upload.Purpose != EnumText.ToText(UploadPurpose.Artifact)
                || upload.OwnerJobAttemptId != attempt.Id)
            {
                return await RejectAsync(
                    ProblemMapping.Problem(ProblemTypes.Conflict, "An artifact upload doesn't belong to this job attempt. Report only uploads this attempt created."),
                    outOfScope: true).ConfigureAwait(false);
            }

            if (!string.Equals(upload.ContentType, expectedContentType, StringComparison.OrdinalIgnoreCase))
            {
                return await RejectAsync(ProblemMapping.Problem(ProblemTypes.Conflict, $"An artifact upload doesn't match this job. Report only {artifactKind} uploaded as {expectedContentType}."))
                    .ConfigureAwait(false);
            }

            if (upload.Status != "completed")
            {
                return await RejectAsync(ProblemMapping.Problem(ProblemTypes.Conflict, "An artifact upload isn't complete. Complete it before reporting the outcome."))
                    .ConfigureAwait(false);
            }
        }

        var failureReason = result == AttemptResult.Succeeded ? null : JobAttempt.FailureReasonOf(unmet);
        var stored = await coordinator.ReportOutcomeAsync(attempt.Id, result, failureReason,
            now => JsonSerializer.Serialize(new OutcomeResponse(EnumText.ToText(result), uploadIds, failureReason, unmet, now), _payloadJson), cancellationToken)
            .ConfigureAwait(false);
        return Stored(stored);

        async Task<IResult> RejectAsync(IResult validationProblem, bool outOfScope = false)
        {
            var (canReport, storedOutcome) = await coordinator.CheckOutcomeReportAsync(attempt.Id, cancellationToken).ConfigureAwait(false);
            if (!canReport)
            {
                return Stored(storedOutcome);
            }

            if (outOfScope)
            {
                await denials.RecordAsync(http, DenialReason.OutOfScope).ConfigureAwait(false);
            }

            return validationProblem;
        }
    }

    private static async Task<(OutcomeRequest? Request, IResult? Problem)> ReadOutcomeAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (!request.HasJsonContentType())
        {
            return (null, ProblemMapping.Problem(ProblemTypes.UnsupportedMediaType));
        }

        var bytes = new byte[MaxOutcomeBytes + 1];
        var length = 0;
        while (length < bytes.Length)
        {
            var read = await request.Body.ReadAsync(bytes.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            length += read;
        }

        if (length > MaxOutcomeBytes)
        {
            return (null, ProblemMapping.Problem(ProblemTypes.TooLarge, "The outcome report exceeds 16 KiB. Send at most one upload ID and shorten the failure details."));
        }

        try
        {
            return (JsonSerializer.Deserialize<OutcomeRequest>(bytes.AsSpan(0, length), _payloadJson), null);
        }
        catch (JsonException)
        {
            return (null, Management.FieldErrors.ForField("body", "Send a valid JSON outcome report."));
        }
    }

    private static IResult Stored(string? payload) =>
        payload is null ? Denials.InactiveJobClaim() : TypedResults.Ok(JsonSerializer.Deserialize<OutcomeResponse>(payload, _payloadJson));

    private static async Task<(UploadSessionRow Session, IReadOnlyList<UploadPartRow> Parts)?> OwnedUploadAsync(
        Guid uploadId, HttpContext http, UploadSessionService uploads, CancellationToken cancellationToken)
    {
        var found = await uploads.GetAsync(uploadId, cancellationToken).ConfigureAwait(false);
        return found is { } upload
            && upload.Session.Purpose == EnumText.ToText(UploadPurpose.Artifact)
            && upload.Session.OwnerJobAttemptId == http.GetCurrentAttempt().Id
                ? upload
                : null;
    }
}
