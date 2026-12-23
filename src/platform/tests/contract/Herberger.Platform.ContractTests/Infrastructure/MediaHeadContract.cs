using System.Net;
using System.Net.Http.Headers;

namespace Herberger.Platform.ContractTests.Infrastructure;

internal static class MediaHeadContract
{
    public static async Task AssertMatchesAsync(
        ResponseSchemaValidator contract, HttpClient client, string path, string contentType, long size)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var request = new HttpRequestMessage(HttpMethod.Head, path);
        using var whole = await client.SendAsync(request, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal(contentType, whole.Content.Headers.ContentType?.MediaType);
        Assert.Equal(size, whole.Content.Headers.ContentLength);
        Assert.Contains("bytes", whole.Headers.AcceptRanges);
        Assert.NotNull(whole.Headers.ETag);
        Assert.Null(whole.Content.Headers.ContentRange);
        await contract.AssertMatchesAsync(whole);

        using var rangeRequest = new HttpRequestMessage(HttpMethod.Head, path);
        rangeRequest.Headers.Range = new RangeHeaderValue(0, 0);
        using var partial = await client.SendAsync(rangeRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal(contentType, partial.Content.Headers.ContentType?.MediaType);
        Assert.Equal(1, partial.Content.Headers.ContentLength);
        Assert.Equal(new ContentRangeHeaderValue(0, 0, size), partial.Content.Headers.ContentRange);
        Assert.Contains("bytes", partial.Headers.AcceptRanges);
        Assert.Equal(whole.Headers.ETag, partial.Headers.ETag);
        await contract.AssertMatchesAsync(partial);
    }
}
