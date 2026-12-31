using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Media;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Paging;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Herberger.Platform.Processing.Jobs;

namespace Herberger.Platform.Api.Management;

public sealed record StaffManagerRequest(string? DisplayName, string? ContactEmail, Guid? RegistrationId);

public sealed record StaffManagerResponse(
    Guid Id, string DisplayName, string ContactEmail, string Status, DateTimeOffset RegisteredAt, DateTimeOffset? RevokedAt,
    DateTimeOffset? LastSeenAt, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? SettlementStatus)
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
    Guid AttemptId, Guid JobId, string Kind, int AttemptNumber, DateTimeOffset ClaimedAt, DateTimeOffset? LastProgressAt, int? ProgressPercent,
    DateTimeOffset? EndedAt, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Result, string? FailureReason, string TraceId, bool HasLog)
{
    public static ManagerAttemptResponse From(JobAttemptRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Id, row.JobId, row.JobKind, row.AttemptNumber, row.ClaimedAt, row.LastProgressAt, row.ProgressPercent, row.EndedAt,
            row.Result, row.FailureReason, row.TraceId, row.LogObjectKey is not null);
    }
}

public sealed record AttemptProgressResponse(int Count, DateTimeOffset? FirstAt, DateTimeOffset? LastAt, short? LastPercent);

public sealed record AttemptEventResponse(
    string Kind, DateTimeOffset OccurredAt, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] JsonElement? Detail);

public sealed record AttemptHistoryResponse(
    string TraceId, AttemptProgressResponse Progress, IReadOnlyList<AttemptEventResponse> Events, IReadOnlyList<AttemptRejectionRow> Rejections,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? NextCursor);

/// <summary>
/// Staff Manager registrations (contracts/management-api.md § Staff Managers, FR-010). Revoking ends every open
/// attempt and queues the revocation email to the contact address (FR-038a).
/// </summary>
public static class StaffManagersEndpoints
{
    public static RouteGroupBuilder MapStaffManagers(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/staff-managers", ListAsync).Produces<PageResponse<StaffManagerResponse>>();
        group.MapPost("/staff-managers", RegisterAsync).Produces<StaffManagerRegisteredResponse>(StatusCodes.Status201Created);
        group.MapGet("/staff-managers/{id:guid}", GetAsync).Produces<StaffManagerResponse>();
        group.MapPost("/staff-managers/{id:guid}/revoke", RevokeAsync).Produces<StaffManagerResponse>();
        group.MapGet("/staff-managers/{id:guid}/attempts", ListAttemptsAsync).Produces<PageResponse<ManagerAttemptResponse>>();
        group.MapGet("/job-attempts/{attemptId:guid}/log", ReadLogAsync).Produces(StatusCodes.Status200OK, contentType: "text/plain");
        group.MapGet("/job-attempts/{attemptId:guid}/history", ReadHistoryAsync).Produces<AttemptHistoryResponse>();
        return group;
    }

    private static async Task<IResult> GetAsync(Guid id, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var row = await database.ReadAsync(s => new GetManagerQuery(id).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return row is null
            ? ProblemMapping.Problem(ProblemTypes.NotFound, "This Staff Manager registration doesn't exist. Reload the list to see the current state.")
            : TypedResults.Ok(StaffManagerResponse.From(row));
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
        var row = await database.WriteAsync(
            async s =>
            {
                var inserted = await new RegisterManagerCommand(id, request.DisplayName!.Trim(), request.ContactEmail!.Trim(), hash, http.GetCurrentMember().Id, time.GetUtcNow())
                    .ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                return inserted == 0 ? null : await new GetManagerQuery(id).ExecuteAsync(s, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The new registration could not be read.");
            },
            cancellationToken).ConfigureAwait(false);
        return row is null
            ? ProblemMapping.Problem(ProblemTypes.Conflict, "This registration already exists. Check its status without creating another secret.")
            : TypedResults.Created(
                new Uri($"{Routing.ApiRoutes.Management}/staff-managers/{id}", UriKind.Relative),
                new StaffManagerRegisteredResponse(row.Id, row.DisplayName, row.ContactEmail, row.Status, row.RegisteredAt, secret));
    }

    private static async Task<IResult> RevokeAsync(
        Guid id, HttpContext http, PlatformDatabase database, JobCoordinator coordinator, CancellationToken cancellationToken)
    {
        var existing = await database.ReadAsync(s => new GetManagerQuery(id).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return ProblemMapping.Problem(ProblemTypes.NotFound, "This Staff Manager registration doesn't exist. Reload the list to see the current state.");
        }

        var row = await coordinator.RevokeManagerAsync(id, http.GetCurrentMember().Id, cancellationToken).ConfigureAwait(false);
        return row is null
            ? ProblemMapping.Problem(ProblemTypes.Conflict, "This registration is already revoked. Register the Manager again if it needs access.")
            : TypedResults.Ok(StaffManagerResponse.From(row));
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

    private static async Task<IResult> ReadLogAsync(
        Guid attemptId, HttpContext context, PlatformDatabase database, MediaReadForwarder forwarder, CancellationToken cancellationToken)
    {
        var attempt = await database.ReadAsync(s => new GetJobAttemptQuery(attemptId).ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        return attempt?.LogObjectKey is { } key
            ? await forwarder.ForwardAsync(context, key).ConfigureAwait(false)
            : ProblemMapping.Problem(ProblemTypes.NotFound, "This attempt has no job log. Review its history instead.");
    }

    private static async Task<IResult> ReadHistoryAsync(
        Guid attemptId, [AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (paging.Limit is < 1)
        {
            return FieldErrors.ForField("limit", $"Use a limit between 1 and {PageRequest.MaximumLimit}.");
        }

        if (!TryReadEventCursor(paging.Cursor, out var afterId))
        {
            return FieldErrors.ForField("cursor", "The cursor is not valid. Start again from the first page.");
        }

        var limit = Math.Min(paging.Limit ?? PageRequest.DefaultLimit, PageRequest.MaximumLimit);
        var history = await database.ReadAsync(
            s => new GetAttemptHistoryQuery(attemptId, afterId, limit).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (history is null)
        {
            return ProblemMapping.Problem(ProblemTypes.NotFound, "This attempt does not exist. Reload the list of jobs.");
        }

        var progress = history.Progress;
        var events = history.Events.Take(limit).Select(e => new AttemptEventResponse(
            e.Kind, e.OccurredAt, e.Detail is null ? null : JsonSerializer.Deserialize<JsonElement>(e.Detail))).ToArray();
        var cursor = history.Events.Count > limit
            ? Base64Url.EncodeToString(Encoding.UTF8.GetBytes(history.Events[limit - 1].Id.ToString(CultureInfo.InvariantCulture)))
            : null;
        return TypedResults.Ok(new AttemptHistoryResponse(progress.TraceId,
            new AttemptProgressResponse(progress.Count, progress.FirstAt, progress.LastAt, progress.LastPercent), events, history.Rejections, cursor));
    }

    private static bool TryReadEventCursor(string? cursor, out long id)
    {
        id = 0;
        if (string.IsNullOrEmpty(cursor))
        {
            return true;
        }

        if (cursor.Length > 32)
        {
            return false;
        }

        try
        {
            return long.TryParse(Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor)), NumberStyles.None, CultureInfo.InvariantCulture, out id)
                && id > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
