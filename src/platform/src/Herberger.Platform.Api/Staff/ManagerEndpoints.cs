using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.Api.Configuration;
using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Api.Routing;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Herberger.Platform.Processing.Jobs;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Api.Staff;

public sealed record ManagerMeResponse(Guid Id, string DisplayName, string Status);

public sealed record AvailableJobResponse(Guid JobId, string Kind, decimal RequiredCpuCores, int RequiredMemoryMib, bool RequiresGpu, int AttemptNumber)
{
    public static AvailableJobResponse From(JobRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.Kind, row.RequiredCpuCores, row.RequiredMemoryMib, row.RequiresGpu, row.AttemptCount + 1);
    }
}

public sealed record ClaimResponse(Guid AttemptId, string JobCredential, DateTimeOffset ClaimExpiresAt, string PlatformBaseUrl, string TraceId);

/// <summary>
/// The Staff Manager's endpoints (contracts/staff-api.md § Manager endpoints): discovery shows only a job's kind,
/// resource needs and attempt number, never club data (User Story 5 scenario 1).
/// </summary>
public static class ManagerEndpoints
{
    public static RouteGroupBuilder MapManagerEndpoints(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.RequireAuthorization(Policies.StaffManager);
        group.MapGet("/me", Me).Produces<ManagerMeResponse>();
        group.MapGet("/jobs/available", ListAvailableAsync).Produces<PageResponse<AvailableJobResponse>>();
        group.MapPost("/jobs/{jobId:guid}/claims", ClaimAsync).Produces<ClaimResponse>(StatusCodes.Status201Created);
        group.MapDelete("/claims/{attemptId:guid}", ReleaseAsync).Produces(StatusCodes.Status204NoContent);
        return group;
    }

    private static Microsoft.AspNetCore.Http.HttpResults.Ok<ManagerMeResponse> Me(HttpContext http)
    {
        var manager = http.GetCurrentManager();
        return TypedResults.Ok(new ManagerMeResponse(manager.Id, manager.DisplayName, manager.Status));
    }

    private static async Task<IResult> ListAvailableAsync(
        [AsParameters] PageParameters paging, string? kind, decimal? maxCpuCores, int? maxMemoryMib, bool? gpuAvailable,
        PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        if (kind is not (null or "detection" or "render"))
        {
            return Management.FieldErrors.ForField("kind", "Use detection or render.");
        }

        var result = await database.ReadAsync(
            s => new ListAvailableJobsQuery(kind, maxCpuCores, maxMemoryMib, gpuAvailable, page).ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(AvailableJobResponse.From));
    }

    private static async Task<IResult> ClaimAsync(
        Guid jobId, HttpContext http, JobCoordinator coordinator, IOptions<HerbergerOptions> options,
        ILogger<ClaimResponse> logger, CancellationToken cancellationToken)
    {
        var (credential, hash) = StaffCredentials.NewJobCredential();
        var claim = await coordinator.ClaimAsync(jobId, http.GetCurrentManager().Id, hash, cancellationToken).ConfigureAwait(false);
        if (claim.TraceId is { } traceId)
        {
            using var activity = StaffAttemptRequests.StartTrace(traceId);
            StaffAttemptRequests.LogResponse(logger, HttpMethods.Post, StatusCodes.Status201Created, claim.AttemptId, traceId);
            return TypedResults.Created(
                new Uri($"{ApiRoutes.StaffManager}/claims/{claim.AttemptId}", UriKind.Relative),
                new ClaimResponse(claim.AttemptId, credential, claim.ClaimExpiresAt, PlatformBaseUrl(http, options.Value), traceId));
        }

        return claim.Status == ClaimStatus.NotFound
            ? ProblemMapping.Problem(ProblemTypes.NotFound, "This job doesn't exist.")
            : ProblemMapping.Problem(ProblemTypes.Conflict, "This job was already claimed or is no longer available. Look for another job.");
    }

    private static async Task<IResult> ReleaseAsync(Guid attemptId, HttpContext http, JobCoordinator coordinator, CancellationToken cancellationToken)
    {
        if (http.Items[StaffAttemptRequests.AssociatedAttemptKey] is not JobAttemptRow)
        {
            return await Denials.NotFoundAsync(http, "This Manager has no claim with this ID. Check the attempt ID.").ConfigureAwait(false);
        }

        return await coordinator.ReleaseAsync(attemptId, http.GetCurrentManager().Id, cancellationToken).ConfigureAwait(false)
            ? TypedResults.NoContent()
            : ProblemMapping.Problem(ProblemTypes.Conflict, "This claim is no longer open. Look for another job.");
    }

    private static string PlatformBaseUrl(HttpContext http, HerbergerOptions options) =>
        options.PublicBaseUrl?.TrimEnd('/') ?? $"{http.Request.Scheme}://{http.Request.Host}";
}
