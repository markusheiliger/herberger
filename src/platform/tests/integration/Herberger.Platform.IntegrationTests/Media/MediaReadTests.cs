using System.Net;
using System.Net.Http.Headers;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.IntegrationTests.Media;

/// <summary>Authorized media reads streamed through the Platform with YARP (research R6; FR-023).</summary>
[Collection(DependenciesCollection.Name)]
public sealed class MediaReadTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private const int Size = 3_000_000;

    [Fact]
    public async Task Range_requests_return_206_with_the_requested_bytes()
    {
        await using var factory = await CreateAsync();
        var (client, videoId, content) = await AcceptedVideoAsync(factory, Size);
        using var _ = client;

        var response = await PlaybackAsync(client, videoId, r => r.Headers.Range = new RangeHeaderValue(1_000_000, null));

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal($"bytes 1000000-{Size - 1}/{Size}", response.Content.Headers.ContentRange?.ToString());
        Assert.Equal(content[1_000_000..], await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Contains("bytes", response.Headers.AcceptRanges);
        AssertNoStoreDetails(factory, response);
    }

    [Fact]
    public async Task Head_and_conditional_requests_work()
    {
        await using var factory = await CreateAsync();
        var (client, videoId, content) = await AcceptedVideoAsync(factory, Size);
        using var _ = client;

        var head = await PlaybackAsync(client, videoId, r => r.Method = HttpMethod.Head);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(Size, head.Content.Headers.ContentLength);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        var etag = head.Headers.ETag;
        Assert.NotNull(etag);

        var current = await PlaybackAsync(client, videoId, r =>
        {
            r.Headers.Range = new RangeHeaderValue(0, 99);
            r.Headers.IfRange = new RangeConditionHeaderValue(etag);
        });
        Assert.Equal(HttpStatusCode.PartialContent, current.StatusCode);
        Assert.Equal(content[..100], await current.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        var changed = await PlaybackAsync(client, videoId, r =>
        {
            r.Headers.Range = new RangeHeaderValue(0, 99);
            r.Headers.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue("\"something-else\""));
        });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(Size, (await changed.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).Length);

        var notModified = await PlaybackAsync(client, videoId, r => r.Headers.IfNoneMatch.Add(etag));
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        Assert.Empty(await notModified.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        var preconditionFailed = await PlaybackAsync(client, videoId, r => r.Headers.IfMatch.Add(new EntityTagHeaderValue("\"something-else\"")));
        Assert.Equal(HttpStatusCode.PreconditionFailed, preconditionFailed.StatusCode);
        Assert.Equal("https://herberger.app/problems/precondition-failed", await ManagementSession.ProblemTypeAsync(preconditionFailed));
        AssertNoStoreDetails(factory, preconditionFailed);

        var unsatisfiable = await PlaybackAsync(client, videoId, r => r.Headers.Range = new RangeHeaderValue(Size + 10, null));
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, unsatisfiable.StatusCode);
        Assert.Equal($"bytes */{Size}", unsatisfiable.Content.Headers.ContentRange?.ToString());
        Assert.Equal("https://herberger.app/problems/range-not-satisfiable", await ManagementSession.ProblemTypeAsync(unsatisfiable));
        await ResponseSchemaValidator.Client.AssertMatchesAsync(unsatisfiable);

        var unsatisfiableHead = await PlaybackAsync(client, videoId, r =>
        {
            r.Method = HttpMethod.Head;
            r.Headers.Range = new RangeHeaderValue(Size + 10, null);
        });
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, unsatisfiableHead.StatusCode);
        Assert.Equal(unsatisfiable.Content.Headers.ContentRange, unsatisfiableHead.Content.Headers.ContentRange);
        Assert.Empty(await unsatisfiableHead.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));

        foreach (var response in new[] { head, current, changed, notModified, unsatisfiable, unsatisfiableHead })
        {
            AssertNoStoreDetails(factory, response);
        }
    }

    [Fact]
    public async Task A_missing_object_is_a_retryable_503_without_store_details()
    {
        await using var factory = await CreateAsync();
        var (client, videoId, _) = await AcceptedVideoAsync(factory, 10);
        using var __ = client;
        var playbackKey = await Seed.QueryAsync<string>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId });
        await factory.Services.GetRequiredService<ObjectStore>().DeleteAsync(playbackKey, TestContext.Current.CancellationToken);

        var response = await PlaybackAsync(client, videoId);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Equal("https://herberger.app/problems/dependency-unavailable", await ManagementSession.ProblemTypeAsync(response));
        AssertNoStoreDetails(factory, response);
    }

    [Fact]
    public async Task A_cancelled_read_stops_the_upstream_request()
    {
        const int size = 256 * 1024 * 1024;
        await using var relay = new TcpRelay(objectStore.Endpoint);
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:ObjectStore:Endpoint"] = relay.Endpoint.ToString() });
        var (client, videoId) = await LargeVideoAsync(factory, size);
        using var _ = client;
        var before = relay.DownstreamBytes;

        using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{ClientSession.Prefix}/videos/{videoId}/playback");
            using var response = await client.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
            var stream = await response.Content.ReadAsStreamAsync(cancel.Token);
            var buffer = new byte[1024 * 1024];
            await stream.ReadAtLeastAsync(buffer, buffer.Length, cancellationToken: cancel.Token);
            await cancel.CancelAsync();
        }

        await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        var transferred = relay.DownstreamBytes - before;
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Assert.Equal(transferred, relay.DownstreamBytes - before);
        Assert.True(transferred < size / 4, $"The store sent {transferred:N0} of {size:N0} bytes after the reader went away.");
    }

    [Fact]
    public async Task Platform_memory_stays_flat_while_reading_a_2_GiB_object()
    {
        const long size = 2L * 1024 * 1024 * 1024;
        await using var factory = await CreateAsync();
        var (client, videoId) = await LargeVideoAsync(factory, size);
        using var _ = client;

        GC.Collect();
        GC.WaitForPendingFinalizers();
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        var peak = baseline;
        long read = 0;
        using (var response = await client.Client.GetAsync($"{ClientSession.Prefix}/videos/{videoId}/playback", HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var stream = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
            var buffer = new byte[81920];
            int n;
            while ((n = await stream.ReadAsync(buffer, TestContext.Current.CancellationToken)) > 0)
            {
                read += n;
                if (read % (64 * 1024 * 1024) < n)
                {
                    peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: false));
                }
            }
        }

        Assert.Equal(size, read);
        Assert.True(peak - baseline < 256L * 1024 * 1024, $"Managed memory grew by {(peak - baseline) / (1024 * 1024):N0} MiB while streaming.");
    }

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    private static async Task<(ClientSession Client, Guid VideoId, byte[] Content)> AcceptedVideoAsync(PlatformFactory factory, int size)
    {
        var (coach, matchId) = await UploadSessionTests.CoachAndMatchAsync(factory);
        var content = UploadSessionTests.Bytes(size, 7);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, content);
        return (await ClientSession.SignInAsync(factory, coach), video.Id, content);
    }

    /// <summary>An accepted video whose playback object is <paramref name="size"/> bytes, stored part by part.</summary>
    private static async Task<(ClientSession Client, Guid VideoId)> LargeVideoAsync(PlatformFactory factory, long size)
    {
        var (coach, matchId) = await UploadSessionTests.CoachAndMatchAsync(factory);
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, [0]);
        var store = factory.Services.GetRequiredService<ObjectStore>();
        var cancellationToken = TestContext.Current.CancellationToken;
        var uploadId = await store.CreateMultipartUploadAsync(video.PlaybackKey, "video/mp4", cancellationToken);
        const long partSize = 64L * 1024 * 1024;
        var parts = new List<UploadedPart>();
        for (var (number, offset) = (1, 0L); offset < size; number++, offset += partSize)
        {
            var length = Math.Min(partSize, size - offset);
            await using var part = new PatternStream(length);
            parts.Add(await store.UploadPartAsync(video.PlaybackKey, uploadId, number, part, length, cancellationToken));
        }

        await store.CompleteMultipartUploadAsync(video.PlaybackKey, uploadId, parts, cancellationToken);
        return (await ClientSession.SignInAsync(factory, coach), video.Id);
    }

    private static Task<HttpResponseMessage> PlaybackAsync(ClientSession client, Guid videoId, Action<HttpRequestMessage>? configure = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"{ClientSession.Prefix}/videos/{videoId}/playback");
        configure?.Invoke(request);
        return client.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static void AssertNoStoreDetails(PlatformFactory factory, HttpResponseMessage response)
    {
        var store = factory.Services.GetRequiredService<ObjectStore>();
        var endpoint = factory.Dependencies.ObjectStoreEndpoint;
        var headers = response.Headers.Concat(response.Content.Headers).ToList();
        Assert.DoesNotContain(headers, h => h.Key.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(headers, h => h.Key.Equals("Server", StringComparison.OrdinalIgnoreCase));
        foreach (var value in headers.SelectMany(h => h.Value))
        {
            Assert.DoesNotContain(store.Bucket, value, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("media/", value, StringComparison.Ordinal);
            Assert.DoesNotContain($":{endpoint.Port}", value, StringComparison.Ordinal);
        }
    }

    /// <summary>A seekable stream of a repeating byte pattern, so large objects need no memory or disk.</summary>
    private sealed class PatternStream(long length) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - Position);
            for (var i = 0; i < n; i++)
            {
                buffer[offset + i] = (byte)((Position + i) % 251);
            }

            Position += n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => length + offset,
        };

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
