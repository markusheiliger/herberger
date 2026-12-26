using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Herberger.Platform.Processing.Jobs;

namespace Herberger.Platform.Api.Management;

public sealed record StaffManagerRequest(string? DisplayName, string? ContactEmail, Guid? RegistrationId);

public sealed record StaffManagerResponse(
    Guid Id, string DisplayName, string ContactEmail, string Status, DateTimeOffset RegisteredAt, DateTimeOffset? RevokedAt,
    DateTimeOffset? LastSeenAt, string? SettlementStatus)
{
    public static StaffManagerResponse From(StaffManagerRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.DisplayName, row.ContactEmail, row.Status, row.RegisteredAt, row.RevokedAt, row.LastSeenAt, row.SettlementStatus);
    }
}

/// <summary>A new registration with its secret, which is returned only this once (research R3).</summary>
public sealed record StaffManagerRegisteredResponse(
    Guid Id, string DisplayName, string ContactEmail, string Status, DateTimeOffset RegisteredAt, string Secret);

public sealed record ManagerAttemptResponse(
    Guid Id, Guid JobId, string JobKind, int AttemptNumber, DateTimeOffset ClaimedAt, DateTimeOffset? LastProgressAt, int? ProgressPercent,
    DateTimeOffset? EndedAt, string? Result, string? FailureReason)
{
    public static ManagerAttemptResponse From(JobAttemptRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.JobId, row.JobKind, row.AttemptNumber, row.ClaimedAt, row.LastProgressAt, row.ProgressPercent, row.EndedAt,
            row.Result, JobAttempt.PublicFailureReason(row.FailureReason));
    }
}

/// <summary>
/// Staff Manager registrations (contracts/management-api.md § Staff Managers, FR-010). Revoking immediately removes
/// access and queues the revocation email (FR-038a); open attempts are settled separately in the background.
/// </summary>
public static class StaffManagersEndpoints
{
    public static RouteGroupBuilder MapStaffManagers(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/staff-managers", ListAsync).Produces<PageResponse<StaffManagerResponse>>();
        group.MapGet("/staff-managers/{id:guid}", GetAsync).Produces<StaffManagerResponse>();
        group.MapPost("/staff-managers", RegisterAsync).Produces<StaffManagerRegisteredResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status409Conflict);
        group.MapPost("/staff-managers/{id:guid}/revoke", RevokeAsync).Produces<StaffManagerResponse>();
        group.MapGet("/staff-managers/{id:guid}/attempts", ListAttemptsAsync).Produces<PageResponse<ManagerAttemptResponse>>();
        return group;
    }

    private static async Task<IResult> ListAsync([AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var result = await database.ReadAsync(s => new ListManagersQuery(page).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(StaffManagerResponse.From));
    }

    private static async Task<IResult> GetAsync(Guid id, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var row = await database.ReadAsync(s => new GetManagerQuery(id).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return row is null
            ? ProblemMapping.Problem(ProblemTypes.NotFound, "This Staff Manager registration doesn't exist. Reload the list to see the current state.")
            : TypedResults.Ok(StaffManagerResponse.From(row));
    }

    private static async Task<IResult> RegisterAsync(
        StaffManagerRequest request, HttpContext http, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken)
    {
        if (FieldErrors.From(
            ("displayName", TextRules.RequireLength(request.DisplayName, 1, Member.DisplayNameMaxLength, "The display name")),
            ("contactEmail", Member.ValidateEmail(request.ContactEmail)),
            ("registrationId", request.RegistrationId == Guid.Empty ? DomainError.Validation("Use a non-empty registration ID.") : null)) is { } invalid)
        {
            return invalid;
        }

        var id = request.RegistrationId ?? Ids.New(time);
        var (secret, hash) = StaffCredentials.NewManagerSecret();
        var command = new RegisterManagerCommand(id, request.DisplayName!.Trim(), request.ContactEmail!.Trim(), hash, http.GetCurrentMember().Id, time.GetUtcNow());
        return await AdministratorWrite.ExecuteAsync(http, database,
            async s => await command.ExecuteAsync(s, cancellationToken).ConfigureAwait(false) == 0
                ? null
                : await new GetManagerQuery(id).ExecuteAsync(s, cancellationToken).ConfigureAwait(false),
            row => row is null
                ? ProblemMapping.Problem(ProblemTypes.Conflict, "This registration already exists. Check its status without submitting it again.")
                : TypedResults.Created(
                    new Uri($"{Routing.ApiRoutes.Management}/staff-managers/{id}", UriKind.Relative),
                    new StaffManagerRegisteredResponse(row.Id, row.DisplayName, row.ContactEmail, row.Status, row.RegisteredAt, secret)),
            cancellationToken).ConfigureAwait(false);
    }

    private static Task<IResult> RevokeAsync(
        Guid id, HttpContext http, PlatformDatabase database, JobCoordinator coordinator, CancellationToken cancellationToken)
    {
        return AdministratorWrite.ExecuteAsync<(bool Found, StaffManagerRow? Revoked)>(http, database,
            async session =>
            {
                var existing = await new GetManagerQuery(id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (existing is null)
                {
                    return (false, null);
                }

                return (true, await coordinator.RevokeManagerAsync(session, id, http.GetCurrentMember().Id, cancellationToken).ConfigureAwait(false)
                    ? await new GetManagerQuery(id).ExecuteAsync(session, cancellationToken).ConfigureAwait(false)
                    : null);
            },
            result => !result.Found
                ? ProblemMapping.Problem(ProblemTypes.NotFound, "This Staff Manager registration doesn't exist. Reload the list to see the current state.")
                : result.Revoked is null
                    ? ProblemMapping.Problem(ProblemTypes.Conflict, "This registration is already revoked. Register the Manager again if it needs access.")
                    : TypedResults.Ok(StaffManagerResponse.From(result.Revoked)),
            cancellationToken);
    }

    private static async Task<IResult> ListAttemptsAsync(
        Guid id, [AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var result = await database.ReadAsync(
            async s => await new GetManagerQuery(id).ExecuteAsync(s, cancellationToken).ConfigureAwait(false) is null
                ? null
                : await new ListManagerAttemptsQuery(id, page).ExecuteAsync(s, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        return result is null
            ? ProblemMapping.Problem(ProblemTypes.NotFound, "This Staff Manager registration doesn't exist. Reload the list to see the current state.")
            : TypedResults.Ok(result.ToResponse(ManagerAttemptResponse.From));
    }
}
