using Herberger.Platform.Api.Authorization;
using Herberger.Platform.Api.Http;
using Herberger.Platform.Persistence.AccessDenials;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Api.Management;

/// <summary>The Access Denial audit trail (FR-005).</summary>
public static class AccessDenialsEndpoints
{
    public static RouteGroupBuilder MapAccessDenials(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapGet("/access-denials", ListAsync).Produces<PageResponse<AccessDenialResponse>>();
        return group;
    }

    private static async Task<IResult> ListAsync(
        [AsParameters] PageParameters paging, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!paging.TryGetRequest(out var page, out var problem))
        {
            return problem!;
        }

        var query = new ListAccessDenialsQuery(page, AccessDenialPurgeService.RetentionCutoff(time));
        var result = await database.ReadAsync(s => query.ExecuteAsync(s, cancellationToken), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(result.ToResponse(AccessDenialResponse.From));
    }
}
