using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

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

        var unsatisfiable = await PlaybackAsync(client, videoId, r => r.Headers.Range = new RangeHeaderValue(Size + 10, null));
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, unsatisfiable.StatusCode);
        Assert.Equal("https://herberger.app/problems/range-not-satisfiable", await ManagementSession.ProblemTypeAsync(unsatisfiable));

        foreach (var response in new[] { head, current, changed, notModified, unsatisfiable })
        {
            AssertNoStoreDetails(factory, response);
        }
    }

    [Fact]
    public async Task Media_read_presign_failure_is_an_unexpected_error_without_private_diagnostics()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var provisioned = await CreateAsync();
        using var logs = DiagnosticLogs.Create();
        var failure = new PresignFailure();
        await using var factory = new PlatformFactory(provisioned.Dependencies, configureServices: services =>
        {
            failure.Register(services);
            DiagnosticLogs.Capture(services, logs);
        });
        var (client, videoId, _) = await AcceptedVideoAsync(factory, Size);
        using var session = client;
        var key = await Seed.QueryAsync<string>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId });

        using var failed = await PlaybackAsync(client, videoId, _ => { });
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Null(failed.Headers.RetryAfter);
        Assert.DoesNotContain(key, await failed.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
        Assert.Contains(logs.Entries, entry => entry.Contains("Media read presign failed: InvalidOperationException", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, entry => entry.Contains(key, StringComparison.Ordinal)
            || entry.Contains("Untrusted presign inner diagnostic", StringComparison.Ordinal));

        failure.Restore();
        using var recovered = await PlaybackAsync(client, videoId, _ => { });
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    [Fact]
    public async Task Authorized_reads_export_only_safe_diagnostics_even_when_the_store_fails()
    {
        await using var provisioned = await CreateAsync();
        await using var relay = new TcpRelay(objectStore.Endpoint);
        using var logs = new DiagnosticExporter<LogRecord>(record =>
            $"{record.CategoryName} {record.Body} {record.FormattedMessage} {record.Exception} " +
            string.Join(" ", record.Attributes ?? []));
        using var traces = new DiagnosticExporter<Activity>(activity =>
            $"{activity.DisplayName} {activity.StatusDescription} " + string.Join(" ", activity.TagObjects) + " " +
            string.Join(" ", activity.Events.SelectMany(item => item.Tags)));
        await using var factory = new PlatformFactory(provisioned.Dependencies with { ObjectStoreEndpoint = relay.Endpoint },
            configureServices: services =>
            {
                services.AddLogging(logging => logging.AddOpenTelemetry(options =>
                    options.AddProcessor(new SimpleLogRecordExportProcessor(logs))));
                services.AddOpenTelemetry().WithTracing(tracing =>
                    tracing.AddProcessor(new SimpleActivityExportProcessor(traces)));
            });
        var (client, videoId, content) = await AcceptedVideoAsync(factory, 10);
        using var _ = client;
        var playbackKey = await Seed.QueryAsync<string>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId });
        var store = factory.Services.GetRequiredService<ObjectStore>();
        var target = await store.GetPresignedReadUrlAsync(playbackKey);

        logs.Entries.Clear();
        traces.Entries.Clear();
        using var range = await PlaybackAsync(client, videoId, r => r.Headers.Range = new RangeHeaderValue(0, 2));
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
        Assert.Equal(content[..3], await range.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        AssertNoDestination();

        await store.DeleteAsync(playbackKey, TestContext.Current.CancellationToken);
        logs.Entries.Clear();
        traces.Entries.Clear();
        await AssertRetryableFailureAsync();
        Assert.Contains(logs.Entries, entry => entry.Contains(
            "The media store returned HTTP 404 for an authorized read", StringComparison.Ordinal));
        AssertNoDestination();

        await relay.StopAsync();
        await AssertRetryableFailureAsync();
        Assert.Contains(logs.Entries, entry => entry.Contains(
            "Media forwarding failed during an authorized read: Request", StringComparison.Ordinal));
        AssertNoDestination();

        async Task AssertRetryableFailureAsync()
        {
            using var response = await PlaybackAsync(client, videoId);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("https://herberger.app/problems/dependency-unavailable", await ManagementSession.ProblemTypeAsync(response));
            Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
            AssertNoStoreDetails(factory, response);
        }

        void AssertNoDestination()
        {
            foreach (var entry in logs.Entries.Concat(traces.Entries))
            {
                Assert.DoesNotContain(target, entry, StringComparison.Ordinal);
                Assert.DoesNotContain(playbackKey, entry, StringComparison.Ordinal);
                Assert.DoesNotContain("X-Amz-Signature", entry, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task S3_object_requests_do_not_export_private_destinations()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var provisioned = await CreateAsync();
        using var logs = new DiagnosticExporter<LogRecord>(record =>
            $"{record.CategoryName} {record.Body} {record.FormattedMessage} {record.Exception} " +
            string.Join(" ", record.Attributes ?? []));
        using var traces = new DiagnosticExporter<Activity>(activity =>
            $"{activity.DisplayName} {activity.StatusDescription} " + string.Join(" ", activity.TagObjects) + " " +
            string.Join(" ", activity.Events.SelectMany(item => item.Tags)));
        await using var factory = new PlatformFactory(provisioned.Dependencies,
            configureServices: services =>
            {
                services.AddLogging(logging => logging.AddOpenTelemetry(options =>
                    options.AddProcessor(new SimpleLogRecordExportProcessor(logs))));
                services.AddOpenTelemetry().WithTracing(tracing =>
                    tracing.AddProcessor(new SimpleActivityExportProcessor(traces)));
            });
        var store = factory.Services.GetRequiredService<ObjectStore>();
        var key = $"private/{Guid.NewGuid():N}.mp4";
        var bytes = new byte[] { 1, 2, 3 };
        using var content = new MemoryStream(bytes);

        var upload = await store.CreateMultipartUploadAsync(key, "video/mp4", ct);
        var part = await store.UploadPartAsync(key, upload, 1, content, content.Length, ct);
        var listed = await store.ListMultipartPartEtagsAsync(key, upload, ct);
        Assert.Equal(part.ETag, listed[1]);
        await store.CompleteMultipartUploadAsync(key, upload, [part], ct);
        var buffer = new byte[bytes.Length];
        Assert.Equal(bytes.Length, await store.ReadPrefixAsync(key, buffer, ct));
        Assert.Equal(bytes, buffer);
        await store.DeleteAsync(key, ct);
        var failure = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => store.ReadPrefixAsync(key, buffer, ct));
        Assert.Equal(HttpStatusCode.NotFound, failure.StatusCode);

        foreach (var entry in logs.Entries.Concat(traces.Entries))
        {
            Assert.DoesNotContain(objectStore.Endpoint.AbsoluteUri, entry, StringComparison.Ordinal);
            Assert.DoesNotContain(key, entry, StringComparison.Ordinal);
        }

        // An ordinary HTTP request to the same host still gets traced after the failed S3 read.
        using var client = new HttpClient();
        var control = new Uri(objectStore.Endpoint, "/telemetry-control");
        using var response = await client.GetAsync(control, ct);
        Assert.Contains(traces.Entries, entry => entry.Contains($"[url.full, {control}]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cancelled_read_stops_the_upstream_request()
    {
        const int size = 16 * 1024 * 1024;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await using var largeObjectStore = new RustFsFixture();
        await largeObjectStore.InitializeAsync();
        await using var relay = new TcpRelay(largeObjectStore.Endpoint);
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, largeObjectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:ObjectStore:Endpoint"] = relay.Endpoint.ToString() });
        var (client, videoId) = await LargeVideoAsync(factory, size);
        using var _ = client;
        var pause = relay.PauseResponseAfter(256 * 1024);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));

        using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{ClientSession.Prefix}/videos/{videoId}/playback");
            using var response = await client.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(size, response.Content.Headers.ContentLength);
            var stream = await response.Content.ReadAsStreamAsync(cancel.Token);
            var buffer = new byte[64 * 1024];
            await stream.ReadAtLeastAsync(buffer, buffer.Length, cancellationToken: cancel.Token);
            await pause.Paused.WaitAsync(cancel.Token);
            Assert.False(pause.Terminated.IsCompleted);
            await cancel.CancelAsync();
        }

        var transferred = await pause.Terminated.WaitAsync(timeout.Token);
        Assert.True(transferred < size, $"The upstream connection closed with {size - transferred:N0} or more bytes outstanding.");
    }

    [Fact]
    public async Task Platform_memory_stays_flat_while_reading_a_2_GiB_object()
    {
        const long size = 2L * 1024 * 1024 * 1024;
        await using var largeObjectStore = new RustFsFixture();
        await largeObjectStore.InitializeAsync();
        await using var factory = await PlatformFactory.CreateAsync(postgres, largeObjectStore, SmtpCaptureServer.UnreachablePort());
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

    [Fact]
    public async Task Prepared_rendition_upload_preserves_bytes_across_part_boundaries()
    {
        const long boundary = 64L * 1024 * 1024;
        const long length = boundary + 17;
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await CreateAsync();
        var store = factory.Services.GetRequiredService<ObjectStore>();
        const string key = "rendition/multipart.mp4";
        await using var content = new PatternStream(length);
        await store.PutRenditionAsync(key, content, "video/mp4", ct);

        var info = await store.GetInfoAsync(key, ct);
        Assert.NotNull(info);
        Assert.Equal(length, info.SizeBytes);
        Assert.Equal("video/mp4", info.ContentType);
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, await store.GetPresignedReadUrlAsync(key));
        request.Headers.Range = new RangeHeaderValue(boundary - 1, boundary + 1);
        using var response = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(Enumerable.Range(-1, 3).Select(i => (byte)((boundary + i) % 251)).ToArray(),
            await response.Content.ReadAsByteArrayAsync(ct));
    }

    [Fact]
    public async Task Failing_a_rendition_part_aborts_the_multipart_upload()
    {
        const long boundary = 64L * 1024 * 1024;
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await CreateAsync();
        var store = factory.Services.GetRequiredService<ObjectStore>();
        const string key = "rendition/failure.mp4";
        await using var broken = new PatternStream(boundary + 1, failAt: boundary);

        var failure = await Record.ExceptionAsync(() => store.PutRenditionAsync(key, broken, "video/mp4", ct));
        Assert.NotNull(failure);
        Assert.Contains("synthetic part read failure", failure.ToString(), StringComparison.Ordinal);
        Assert.Null(await store.GetInfoAsync(key, ct));
        using var s3 = new AmazonS3Client(new BasicAWSCredentials(RustFsFixture.AccessKey, RustFsFixture.SecretKey),
            new AmazonS3Config { ServiceURL = objectStore.Endpoint.ToString(), ForcePathStyle = true, UseHttp = true, AuthenticationRegion = "us-east-1" });
        var uploads = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = store.Bucket, Prefix = key }, ct);
        Assert.Empty(uploads.MultipartUploads ?? []);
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
    private sealed class PatternStream(long length, long? failAt = null) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= failAt)
            {
                throw new IOException("synthetic part read failure");
            }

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
