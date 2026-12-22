using Herberger.Platform.Api.Problems;
using Herberger.Platform.Persistence.Paging;

namespace Herberger.Platform.Api.Http;

/// <summary>The <c>limit</c> and <c>cursor</c> query parameters of every list (FR-021).</summary>
public readonly record struct PageParameters(int? Limit, string? Cursor)
{
    /// <summary>Returns the page request, or a <c>validation-failed</c> problem for a bad limit or cursor.</summary>
    public bool TryGetRequest(out PageRequest request, out IResult? problem)
    {
        var parsed = KeysetPage.TryCreateRequest(Limit, Cursor);
        if (parsed is null)
        {
            request = new PageRequest(PageRequest.DefaultLimit, null);
            problem = ProblemMapping.Validation(new Dictionary<string, string[]>
            {
                [Limit is < 1 ? "limit" : "cursor"] = [Limit is < 1
                    ? $"Use a limit between 1 and {PageRequest.MaximumLimit}."
                    : "The cursor is not valid. Start again from the first page."],
            });
            return false;
        }

        request = parsed;
        problem = null;
        return true;
    }
}

/// <summary>The collection shape <c>{ items, nextCursor }</c> (contracts/http-conventions.md).</summary>
public sealed record PageResponse<T>(
    IReadOnlyList<T> Items,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)] string? NextCursor);

public static class Paging
{
    public static PageResponse<TOut> ToResponse<TIn, TOut>(this Page<TIn> page, Func<TIn, TOut> map)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(map);
        return new PageResponse<TOut>(page.Items.Select(map).ToArray(), page.NextCursor);
    }
}
