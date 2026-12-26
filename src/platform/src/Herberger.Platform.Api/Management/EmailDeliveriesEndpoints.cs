using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Persistence.Email;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Api.Management;

public sealed record EmailRetryResponse(string Status);

/// <summary>Email delivery failures, shown to administrators only, and retrying them (FR-038a).</summary>
public static class EmailDeliveriesEndpoints
{
    private static readonly string[] _statuses = ["queued", "sent", "failed"];

    public static RouteGroupBuilder MapEmailDeliveries(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/email-deliveries", ListAsync).Produces<PageResponse<EmailDeliveryResponse>>();
        group.MapPost("/email-deliveries/{id:guid}/retry", RetryAsync).Produces(StatusCodes.Status202Accepted);
        group.MapGet("/email-deliveries/{id:guid}/retries/{operationId:guid}", GetRetryAsync).Produces<EmailRetryResponse>();
        return group;
    }

    private static async Task<IResult> ListAsync(
        string? status, Guid? deliveryId, [AsParameters] PageParameters paging, PlatformDatabase database, CancellationToken cancellationToken)
    {
        if (status is not null && !_statuses.Contains(status, StringComparer.Ordinal))
        {
            return FieldErrors.ForField("status", "Use queued, sent or failed.");
        }

        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var result = await database.ReadAsync(s => new ListEmailDeliveriesQuery(status, page, deliveryId).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(EmailDeliveryResponse.From));
    }

    private static Task<IResult> RetryAsync(
        Guid id, Guid? operationId, HttpContext http, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken) =>
        AdministratorWrite.ExecuteAsync(http, database,
            s => new RetryEmailDeliveryCommand(id, time.GetUtcNow(), operationId).ExecuteAsync(s, cancellationToken),
            result => !result.Found
                ? ProblemMapping.Problem(ProblemTypes.NotFound, "This email delivery doesn't exist. Reload the list to see the current state.")
                : result.Retried
                    ? TypedResults.Accepted(operationId is { } operation ? $"/api/management/v1/email-deliveries/{id}/retries/{operation}" : null)
                    : ProblemMapping.Problem(ProblemTypes.Conflict,
                        "This delivery is not marked as failed. Refresh the email delivery list and retry only if it shows a failure."),
            cancellationToken);

    private static async Task<IResult> GetRetryAsync(Guid id, Guid operationId, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var status = await database.ReadAsync(
            s => new GetEmailRetryStatusQuery(id, operationId).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return status is null
            ? ProblemMapping.Problem(ProblemTypes.NotFound, "This retry could not be found. Check the email delivery list.")
            : TypedResults.Ok(new EmailRetryResponse(status));
    }
}
