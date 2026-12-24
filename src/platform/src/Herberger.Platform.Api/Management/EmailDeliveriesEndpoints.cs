using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Api.Routing;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Api.Management;

/// <summary>Email delivery failures, shown to administrators only, and retrying them (FR-038a).</summary>
public static class EmailDeliveriesEndpoints
{
    private static readonly string[] _statuses = ["queued", "sent", "failed"];

    public static RouteGroupBuilder MapEmailDeliveries(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/email-deliveries", ListAsync).Produces<PageResponse<EmailDeliveryResponse>>();
        group.MapGet("/email-deliveries/{id:guid}", GetAsync).Produces<EmailDeliveryResponse>();
        group.MapPost("/email-deliveries/{id:guid}/retry", RetryAsync).Produces(StatusCodes.Status202Accepted);
        return group;
    }

    private static async Task<IResult> GetAsync(Guid id, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var delivery = await database.ReadAsync(s => new GetEmailDeliveryQuery(id).ExecuteAsync(s, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        return delivery is null
            ? ProblemMapping.Problem(ProblemTypes.NotFound, "This email delivery doesn't exist. Reload the list to see the current state.")
            : TypedResults.Ok(EmailDeliveryResponse.From(delivery));
    }

    private static async Task<IResult> ListAsync(
        string? status, [AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (status is not null && !_statuses.Contains(status, StringComparer.Ordinal))
        {
            return FieldErrors.ForField("status", "Use queued, sent or failed.");
        }

        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var result = await database.ReadAsync(s => new ListEmailDeliveriesQuery(status, page).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(EmailDeliveryResponse.From));
    }

    private static async Task<IResult> RetryAsync(Guid id, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken)
    {
        var (found, retried) = await database.WriteAsync(
            s => new RetryEmailDeliveryCommand(id, time.GetUtcNow()).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return !found
            ? ProblemMapping.Problem(ProblemTypes.NotFound, "This email delivery doesn't exist. Reload the list to see the current state.")
            : retried
                ? TypedResults.Accepted(new Uri($"{ApiRoutes.Management}/email-deliveries/{id}", UriKind.Relative))
                : ProblemMapping.Problem(ProblemTypes.Conflict, "Only failed deliveries can be retried. This one is queued or already sent.");
    }
}
