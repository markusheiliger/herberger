using System.Net;
using System.Net.Http.Headers;

namespace Herberger.Platform.ContractTests.Infrastructure;

internal static class MediaHeadContract
{
    public static async Task AssertReadableAsync(ResponseSchemaValidator contract, HttpClient client, string path, long size)
    {
        var ct = TestContext.Current.CancellationToken;
        using var fullRequest = new HttpRequestMessage(HttpMethod.Head, path);
        using var full = await client.SendAsync(fullRequest, ct);
        await contract.AssertMatchesAsync(full);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Equal(size, full.Content.Headers.ContentLength);
        Assert.Equal("video/mp4", full.Content.Headers.ContentType?.MediaType);
        Assert.Contains("bytes", full.Headers.AcceptRanges);
        Assert.NotNull(full.Headers.ETag);
        Assert.Null(full.Headers.Location);

        using var rangeRequest = new HttpRequestMessage(HttpMethod.Head, path);
        rangeRequest.Headers.Range = new RangeHeaderValue(1, 2);
        using var range = await client.SendAsync(rangeRequest, ct);
        await contract.AssertMatchesAsync(range);
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
        Assert.Equal(2, range.Content.Headers.ContentLength);
        Assert.Equal(new ContentRangeHeaderValue(1, 2, size), range.Content.Headers.ContentRange);
        Assert.Equal("video/mp4", range.Content.Headers.ContentType?.MediaType);
        Assert.Equal(full.Headers.ETag, range.Headers.ETag);
        Assert.Null(range.Headers.Location);
    }
}
