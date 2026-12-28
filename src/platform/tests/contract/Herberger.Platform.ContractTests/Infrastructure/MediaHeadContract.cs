using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Herberger.Platform.ContractTests.Infrastructure;

internal static class MediaHeadContract
{
    public static async Task AssertReadableAsync(
        ResponseSchemaValidator contract, HttpClient client, string path, byte[] content, string mediaType = "video/mp4")
    {
        var ct = TestContext.Current.CancellationToken;
        var size = content.LongLength;
        using var fullRequest = new HttpRequestMessage(HttpMethod.Head, path);
        using var full = await client.SendAsync(fullRequest, ct);
        await contract.AssertMatchesAsync(full);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Equal(size, full.Content.Headers.ContentLength);
        Assert.Equal(mediaType, full.Content.Headers.ContentType?.MediaType);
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
        Assert.Equal(mediaType, range.Content.Headers.ContentType?.MediaType);
        Assert.Equal(full.Headers.ETag, range.Headers.ETag);
        Assert.Null(range.Headers.Location);

        var etag = Assert.IsType<EntityTagHeaderValue>(full.Headers.ETag);
        Assert.False(etag.IsWeak);
        Assert.NotNull(full.Content.Headers.LastModified);
        var lastModified = full.Content.Headers.LastModified.Value;
        var staleDate = lastModified.AddSeconds(-1);
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            foreach (var (validator, matches) in new (RangeConditionHeaderValue, bool)[]
            {
                (new(etag), true),
                (new(new EntityTagHeaderValue("\"stale\"")), false),
                (new(lastModified), true),
                (new(staleDate), false),
            })
            {
                using var request = new HttpRequestMessage(method, path);
                request.Headers.Range = new RangeHeaderValue(1, 2);
                request.Headers.IfRange = validator;
                using var response = await client.SendAsync(request, ct);
                await AssertRepresentationAsync(
                    contract, response, mediaType, etag, lastModified, content, matches, validator.ToString());
            }

            using var modifiedRequest = new HttpRequestMessage(method, path);
            modifiedRequest.Headers.IfModifiedSince = lastModified;
            using var notModified = await client.SendAsync(modifiedRequest, ct);
            await AssertEmptyAsync(contract, notModified, HttpStatusCode.NotModified);

            using var changedRequest = new HttpRequestMessage(method, path);
            changedRequest.Headers.IfModifiedSince = staleDate;
            using var changed = await client.SendAsync(changedRequest, ct);
            await AssertRepresentationAsync(
                contract, changed, mediaType, etag, lastModified, content, false, "stale If-Modified-Since");

            using var unmodifiedRequest = new HttpRequestMessage(method, path);
            unmodifiedRequest.Headers.IfUnmodifiedSince = lastModified;
            using var unmodified = await client.SendAsync(unmodifiedRequest, ct);
            await AssertRepresentationAsync(
                contract, unmodified, mediaType, etag, lastModified, content, false, "matching If-Unmodified-Since");

            using var modifiedSinceRequest = new HttpRequestMessage(method, path);
            modifiedSinceRequest.Headers.IfUnmodifiedSince = staleDate;
            using var modifiedSince = await client.SendAsync(modifiedSinceRequest, ct);
            await AssertReadErrorAsync(
                contract, modifiedSince, HttpStatusCode.PreconditionFailed, "precondition-failed", "Refresh the media metadata");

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

    private static async Task AssertRepresentationAsync(
        ResponseSchemaValidator contract, HttpResponseMessage response, string mediaType, EntityTagHeaderValue etag,
        DateTimeOffset lastModified, byte[] content, bool partial, string condition)
    {
        var expectedStatus = partial ? HttpStatusCode.PartialContent : HttpStatusCode.OK;
        Assert.True(response.StatusCode == expectedStatus,
            $"{response.RequestMessage!.Method} {condition}: expected {(int)expectedStatus}, got {(int)response.StatusCode}.");
        await contract.AssertMatchesAsync(response);
        Assert.Equal(mediaType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(partial ? 2 : content.LongLength, response.Content.Headers.ContentLength);
        Assert.Equal(partial ? new ContentRangeHeaderValue(1, 2, content.LongLength) : null, response.Content.Headers.ContentRange);
        Assert.Equal(etag, response.Headers.ETag);
        Assert.Equal(lastModified, response.Content.Headers.LastModified);
        Assert.Null(response.Headers.Location);
        Assert.DoesNotContain(response.Headers, header => header.Key.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase));
        var body = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        if (response.RequestMessage!.Method == HttpMethod.Head)
        {
            Assert.Empty(body);
        }
        else
        {
            Assert.Equal(partial ? content[1..3] : content, body);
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
