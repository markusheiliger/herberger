using Herberger.Platform.Api.Http;
using Herberger.Platform.Persistence.Paging;
using Microsoft.AspNetCore.Http;

namespace Herberger.Platform.UnitTests.Http;

public sealed class PagingTests
{
    [Fact]
    public void Default_page_size_is_50()
    {
        Assert.True(new PageParameters(null, null).TryGetRequest(out var request, out _));
        Assert.Equal(50, request.Limit);
        Assert.Null(request.After);
    }

    [Fact]
    public void Page_size_is_capped_at_100()
    {
        Assert.True(new PageParameters(500, null).TryGetRequest(out var request, out _));
        Assert.Equal(100, request.Limit);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(10, "not-a-cursor")]
    public void Invalid_limit_or_cursor_is_a_validation_problem(int limit, string? cursor)
    {
        Assert.False(new PageParameters(limit, cursor).TryGetRequest(out _, out var problem));
        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(problem).StatusCode);
    }

    [Fact]
    public void Cursor_round_trips_to_the_last_item_of_the_page()
    {
        var start = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);
        var rows = Enumerable.Range(0, 4).Select(i => new KeysetCursor(start.AddMinutes(i), Guid.CreateVersion7(start))).ToArray();
        var page = KeysetPage.Create(rows, new PageRequest(3, null), r => r);

        Assert.Equal(3, page.Items.Count);
        Assert.NotNull(page.NextCursor);
        Assert.True(new PageParameters(3, page.NextCursor).TryGetRequest(out var next, out _));
        Assert.Equal(rows[2], next.After);
    }

    [Fact]
    public void Last_page_has_no_cursor()
    {
        var page = KeysetPage.Create(new[] { 1, 2 }, new PageRequest(3, null), _ => default);

        Assert.Null(page.NextCursor);
    }
}
