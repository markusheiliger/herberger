using Herberger.Platform.Api.Http;
using Herberger.Platform.Api.Problems;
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
        group.MapPost("/email-deliveries/{id:guid}/retry", RetryAsync).Produces(StatusCodes.Status202Accepted);
        group.MapGet("/email-deliveries/{id:guid}/retries/{operationId:guid}", GetReceiptAsync).Produces<EmailRetryReceiptResponse>();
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

    private static async Task<IResult> RetryAsync(Guid id, Guid? operationId, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken)
    {
        var (found, retried) = await database.WriteAsync(
            s => new RetryEmailDeliveryCommand(id, time.GetUtcNow(), operationId).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return !found
            ? ProblemMapping.Problem(ProblemTypes.NotFound, "This email delivery doesn't exist. Reload the list to see the current state.")
            : retried
                ? TypedResults.Accepted(operationId is null ? null : $"{Routing.ApiRoutes.Management}/email-deliveries/{id}/retries/{operationId}")
                : ProblemMapping.Problem(ProblemTypes.Conflict, "Only failed deliveries can be retried. This one is queued or already sent. Refresh Email deliveries to check its current status.");
    }

    private static async Task<IResult> GetReceiptAsync(Guid id, Guid operationId, PlatformDatabase database, CancellationToken cancellationToken)
    {
        var status = await database.ReadAsync(
            s => new GetEmailRetryReceiptQuery(id, operationId).ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return status is null
            ? ProblemMapping.Problem(ProblemTypes.NotFound, "This retry receipt doesn't exist. Check the email delivery before retrying.")
            : TypedResults.Ok(new EmailRetryReceiptResponse(status));
    }
}

/// <summary>The status of a specific email retry.</summary>
public sealed record EmailRetryReceiptResponse(string Status);
