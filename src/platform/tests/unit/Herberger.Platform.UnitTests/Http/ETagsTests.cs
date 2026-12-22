using Herberger.Platform.Api.Http;
using Microsoft.AspNetCore.Http;

namespace Herberger.Platform.UnitTests.Http;

public sealed class ETagsTests
{
    [Fact]
    public void Missing_if_match_is_428()
    {
        Assert.False(ETags.TryGetExpectedVersion(new DefaultHttpContext().Request, out _, out var problem));
        Assert.Equal(428, Assert.IsAssignableFrom<IStatusCodeHttpResult>(problem).StatusCode);
    }

    [Theory]
    [InlineData("W/\"3\"")]
    [InlineData("\"abc\"")]
    [InlineData("garbage")]
    public void Unusable_if_match_is_409(string header)
    {
        var request = new DefaultHttpContext().Request;
        request.Headers.IfMatch = header;

        Assert.False(ETags.TryGetExpectedVersion(request, out _, out var problem));
        Assert.Equal(409, Assert.IsAssignableFrom<IStatusCodeHttpResult>(problem).StatusCode);
    }

    [Fact]
    public void Etag_round_trips_the_version()
    {
        var request = new DefaultHttpContext().Request;
        request.Headers.IfMatch = ETags.Format(7);

        Assert.True(ETags.TryGetExpectedVersion(request, out var version, out _));
        Assert.Equal(7, version);
    }
}
