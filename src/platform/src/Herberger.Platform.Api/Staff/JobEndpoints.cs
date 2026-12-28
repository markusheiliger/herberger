using System.Text.Json;
using System.Text.Json.Serialization;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.Api.Configuration;
using Herberger.Platform.Api.Media;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Api.Routing;
using Herberger.Platform.Api.Uploads;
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

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProgressRequest(int? Percent);

public sealed record ProgressResponse(DateTimeOffset ClaimExpiresAt);

public sealed record ArtifactUploadCreateRequest(string? FileName, long? SizeBytes, string? ContentType, string? Kind);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OutcomeRequest(string? Result, IReadOnlyList<Guid>? ArtifactUploadIds, bool? ResourceNeedsUnmet);

/// <summary>The stored outcome of an attempt; a repeated report returns it unchanged (FR-031).</summary>
public sealed record OutcomeResponse(string Result, IReadOnlyList<Guid> ArtifactUploadIds, string? FailureReason, bool ResourceNeedsUnmet, DateTimeOffset ReportedAt);

/// <summary>
/// The Staff SDK's endpoints for one job attempt (contracts/staff-api.md § Job endpoints). The job is identified by
/// the credential alone; paths never name a job, so a container can't reach another job's data (User Story 5
/// scenario 5, FR-029).
/// </summary>
public static class JobEndpoints
{
    private const string Uploads = "/artifacts/uploads";

    private static readonly JsonSerializerOptions _payloadJson = new(JsonSerializerDefaults.Web);

    public static RouteGroupBuilder MapJobEndpoints(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.RequireAuthorization(Policies.JobCredential);
        group.MapGet(string.Empty, DescribeAsync).Produces<JobDescriptorResponse>();
        group.MapMethods("/inputs/{inputId:guid}", [HttpMethods.Get, HttpMethods.Head], ReadInputAsync)
            .Produces(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .Produces(StatusCodes.Status206PartialContent, contentType: "application/octet-stream");
        group.MapPost("/progress", ProgressAsync).Produces<ProgressResponse>();
        group.MapPost(Uploads, CreateUploadAsync).Produces<UploadCreatedResponse>(StatusCodes.Status201Created);
        group.MapPut(Uploads + "/{uploadId:guid}/parts/{partNumber:int}", PutPartAsync)
            .Produces(StatusCodes.Status204NoContent)
            .WithMetadata(new RequestSizeLimitAttribute(UploadSessionService.MaxPartSize));
        group.MapGet(Uploads + "/{uploadId:guid}", GetUploadAsync).Produces<UploadProgressResponse>();
        group.MapPost(Uploads + "/{uploadId:guid}/complete", CompleteUploadAsync).Produces<UploadProgressResponse>();
        group.MapDelete(Uploads + "/{uploadId:guid}", CancelUploadAsync).Produces(StatusCodes.Status204NoContent);
        group.MapPost("/outcome", ReportOutcomeAsync).WithMetadata(new ReplaysJobOutcome()).Produces<OutcomeResponse>();
        return group;
    }

    private static async Task<IResult> DescribeAsync(HttpContext http, PlatformDatabase database, ObjectStore objectStore, CancellationToken cancellationToken)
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
            var size = input.SizeBytes ?? (await objectStore.GetInfoAsync(input.ObjectKey, cancellationToken).ConfigureAwait(false))?.SizeBytes;
            if (size is null)
            {
                http.Response.Headers.RetryAfter = "5";
                return ProblemMapping.Problem(ProblemTypes.DependencyUnavailable, "A job input is unavailable. Try again in a moment.");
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
        return expiresAt is null ? await EndedAsync(http).ConfigureAwait(false) : TypedResults.Ok(new ProgressResponse(expiresAt.Value));
    }

    private static async Task<IResult> CreateUploadAsync(
        ArtifactUploadCreateRequest request, HttpContext http, UploadSessionService uploads, IOptions<HerbergerOptions> options, CancellationToken cancellationToken)
    {
        var attempt = http.GetCurrentAttempt();
        var expectedKind = Job.ArtifactKindOf(EnumText.Parse<JobKind>(attempt.JobKind));
        if (!string.Equals(request.Kind, expectedKind, StringComparison.Ordinal))
        {
            return Management.FieldErrors.ForField("kind", $"This job produces {expectedKind}.");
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

        var completion = await uploads.CompleteAsync(uploadId, (_, _, _) => Task.CompletedTask, cancellationToken).ConfigureAwait(false);
        if (completion.Problem is not null)
        {
            return completion.Problem;
        }

        var found = await uploads.GetAsync(uploadId, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(UploadProgressResponse.From(found!.Value.Session, found.Value.Parts));
    }

    private static async Task<IResult> CancelUploadAsync(Guid uploadId, HttpContext http, UploadSessionService uploads, CancellationToken cancellationToken)
    {
        var owned = await OwnedUploadAsync(uploadId, http, uploads, cancellationToken).ConfigureAwait(false);
        return owned is null
            ? await Denials.NotFoundAsync(http).ConfigureAwait(false)
            : await uploads.AbortAsync(owned.Value.Session, cancellationToken).ConfigureAwait(false) ?? TypedResults.NoContent();
    }

    private static async Task<IResult> ReportOutcomeAsync(
        OutcomeRequest request, HttpContext http, UploadSessionService uploads, JobCoordinator coordinator,
        AccessDenialRecorder denials, TimeProvider time, CancellationToken cancellationToken)
    {
        var attempt = http.GetCurrentAttempt();
        if (attempt.EndedAt is not null)
        {
            return await StoredAsync(http, attempt.OutcomePayload).ConfigureAwait(false);
        }

        if (request.Result is not ("succeeded" or "failed"))
        {
            return Management.FieldErrors.ForField("result", "Report succeeded or failed.");
        }

        var unmet = request.ResourceNeedsUnmet ?? false;
        var result = JobAttempt.ResultOf(request.Result == "succeeded", unmet);
        UploadSessionRow? artifact = null;
        if (result == AttemptResult.Succeeded)
        {
            if (request.ArtifactUploadIds is [var uploadId])
            {
                var owned = await OwnedUploadAsync(uploadId, http, uploads, cancellationToken).ConfigureAwait(false);
                var kind = Job.ArtifactKindOf(EnumText.Parse<JobKind>(attempt.JobKind));
                if (owned is { Session: { Status: "completed", ResultId: not null } completed }
                    && string.Equals(completed.ContentType, Job.ArtifactContentTypeOf(kind), StringComparison.OrdinalIgnoreCase))
                {
                    artifact = completed;
                }
            }

            if (artifact is null)
            {
                await denials.RecordAsync(http, Domain.Authorization.DenialReason.OutOfScope).ConfigureAwait(false);
                return ProblemMapping.Problem(ProblemTypes.Conflict, "A successful outcome requires exactly one completed artifact upload for this attempt. Complete the upload, then report success using only its upload ID.");
            }
        }

        var failureReason = result == AttemptResult.Succeeded ? null : JobAttempt.FailureReasonOf(unmet);
        var outcome = new OutcomeResponse(EnumText.ToText(result), artifact is null ? [] : [artifact.Id], failureReason, unmet, time.GetUtcNow());
        var stored = await coordinator.ReportOutcomeAsync(
            attempt, result, failureReason, JsonSerializer.Serialize(outcome, _payloadJson), artifact, cancellationToken)
            .ConfigureAwait(false);
        return await StoredAsync(http, stored).ConfigureAwait(false);
    }

    private static async Task<IResult> StoredAsync(HttpContext http, string? payload) =>
        payload is null ? await EndedAsync(http).ConfigureAwait(false) : TypedResults.Ok(JsonSerializer.Deserialize<OutcomeResponse>(payload, _payloadJson));

    private static Task<IResult> EndedAsync(HttpContext http) =>
        Denials.UnauthenticatedAsync(http, "This job attempt has ended. Stop work on this attempt and ask the Staff Manager for a new claim.", Domain.Authorization.DenialReason.Expired);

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
