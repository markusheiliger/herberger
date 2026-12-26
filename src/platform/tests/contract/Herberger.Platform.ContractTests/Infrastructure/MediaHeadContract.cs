using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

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

        var etag = Assert.IsType<EntityTagHeaderValue>(full.Headers.ETag);
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            using var conditionalRequest = new HttpRequestMessage(method, path);
            conditionalRequest.Headers.IfNoneMatch.Add(etag);
            using var conditional = await client.SendAsync(conditionalRequest, ct);
            await AssertEmptyAsync(contract, conditional, HttpStatusCode.NotModified);

            using var staleRequest = new HttpRequestMessage(method, path);
            staleRequest.Headers.IfMatch.Add(new EntityTagHeaderValue("\"stale\""));
            using var stale = await client.SendAsync(staleRequest, ct);
            await AssertReadErrorAsync(contract, stale, HttpStatusCode.PreconditionFailed, "precondition-failed", "Refresh the media metadata");

            using var outsideRequest = new HttpRequestMessage(method, path);
            outsideRequest.Headers.Range = new RangeHeaderValue(size, null);
            using var outside = await client.SendAsync(outsideRequest, ct);
            await AssertReadErrorAsync(contract, outside, HttpStatusCode.RequestedRangeNotSatisfiable, "range-not-satisfiable", "Request a range within the media length");
            if (outside.Content.Headers.ContentRange is { } contentRange)
            {
                Assert.Equal(new ContentRangeHeaderValue(size), contentRange);
            }
        }
    }

    public static async Task AssertUnavailableAsync(ResponseSchemaValidator contract, HttpClient client, string path)
    {
        var ct = TestContext.Current.CancellationToken;
        using var get = await client.GetAsync(path, ct);
        await contract.AssertMatchesAsync(get);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, get.StatusCode);
        Assert.Equal("https://herberger.app/problems/dependency-unavailable", await ManagementSession.ProblemTypeAsync(get));
        Assert.True(get.Headers.RetryAfter?.Delta > TimeSpan.Zero);

        using var request = new HttpRequestMessage(HttpMethod.Head, path);
        using var head = await client.SendAsync(request, ct);
        await AssertEmptyAsync(contract, head, HttpStatusCode.ServiceUnavailable);
        Assert.Equal(get.Headers.RetryAfter, head.Headers.RetryAfter);
    }

    private static async Task AssertReadErrorAsync(
        ResponseSchemaValidator contract, HttpResponseMessage response, HttpStatusCode status, string slug, string nextStep)
    {
        if (response.RequestMessage!.Method == HttpMethod.Head)
        {
            await AssertEmptyAsync(contract, response, status);
            return;
        }

        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        await contract.AssertMatchesAsync(response);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var problem = body.RootElement;
        Assert.Equal($"https://herberger.app/problems/{slug}", problem.GetProperty("type").GetString());
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("traceId").GetString()));
        Assert.StartsWith(nextStep, problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    private static async Task AssertEmptyAsync(ResponseSchemaValidator contract, HttpResponseMessage response, HttpStatusCode status)
    {
        await contract.AssertMatchesAsync(response);
        Assert.Equal(status, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }
}
