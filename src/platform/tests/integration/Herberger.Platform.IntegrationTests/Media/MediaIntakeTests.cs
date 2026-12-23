using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Recovery;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Processing.Media;
using Herberger.Platform.Processing.Recovery;
using Herberger.Platform.Processing.Workflows;
using Herberger.Platform.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WorkflowCore.Interface;
using WorkflowCore.Models;
using Yarp.ReverseProxy.Forwarder;

namespace Herberger.Platform.IntegrationTests.Media;

/// <summary>
/// Platform-side inspection and preparation of uploaded video with real FFmpeg (research R10; FR-024, FR-025).
/// The clips are generated at test time, so no media files live in the repository.
/// </summary>
[Collection(DependenciesCollection.Name)]
public sealed class MediaIntakeTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Noisy_process_is_drained_with_bounded_capture_and_late_source_errors_are_detected()
    {
        using var supervisor = new FfmpegSupervisor(
            Options.Create(new MediaLimits { ProcessTimeoutSeconds = 10 }), NullLogger<FfmpegSupervisor>.Instance);
        var result = await supervisor.RunAsync("bash",
            ["-c", "printf '%1048576s' output; printf '%1048576s\\n' diagnostic >&2; printf '%s' '[https @ 0x123] [error] read failed' >&2"],
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(result.OutputTruncated);
        Assert.Equal(FfmpegSupervisor.MaxCapturedOutputLength, result.StandardOutput.Length);
        Assert.Equal(FfmpegSupervisor.MaxCapturedErrorLength, result.StandardError.Length);
        Assert.True(result.SourceReadFailed);
        Assert.DoesNotContain("read failed", result.StandardError, StringComparison.Ordinal);
    }

    private static readonly TimeSpan _intakeTimeout = TimeSpan.FromSeconds(90);

    [Fact]
    public async Task H264_in_mkv_is_accepted_with_a_fast_start_mp4_and_recorded_properties()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateClipAsync(
            "mkv", "-vf", "scale=640:480,noise=alls=100:allf=t+u", "-c:v", "libx264", "-qp", "0", "-pix_fmt", "yuv420p");

        var uploadsPath = $"/matches/{matchId}/videos/uploads";
        using var created = await client.SendAsync(HttpMethod.Post, uploadsPath,
            new { fileName = "game.mkv", sizeBytes = clip.LongLength, contentType = "video/x-matroska" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var upload = await ManagementSession.JsonAsync(created);
        var uploadId = upload.GetProperty("uploadId").GetGuid();
        var partSize = upload.GetProperty("partSizeBytes").GetInt32();
        var partNumber = 1;
        foreach (var part in clip.Chunk(partSize))
        {
            using var stored = await client.PutPartAsync(matchId, uploadId, partNumber++, part);
            Assert.Equal(HttpStatusCode.NoContent, stored.StatusCode);
        }

        using var completed = await client.SendAsync(HttpMethod.Post, $"{uploadsPath}/{uploadId}/complete");
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var video = await WaitForInspectionAsync(client, videoId);

        Assert.Equal("accepted", video.GetProperty("inspectionState").GetString());
        Assert.Equal("h264", video.GetProperty("videoCodec").GetString());
        Assert.Contains("matroska", video.GetProperty("container").GetString(), StringComparison.Ordinal);
        Assert.Equal(640, video.GetProperty("width").GetInt32());
        Assert.Equal(480, video.GetProperty("height").GetInt32());
        Assert.InRange(video.GetProperty("durationMs").GetInt64(), 1900, 2100);
        Assert.Equal(25, video.GetProperty("frameRate").GetDouble(), 0.01);

        var playbackKey = await Seed.QueryAsync<string>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId });
        Assert.Equal($"media/{videoId:N}/playback.mp4", playbackKey);
        var store = await MediaSeed.StoreAsync(factory);
        var info = await store.GetInfoAsync(playbackKey, TestContext.Current.CancellationToken);
        Assert.NotNull(info);
        Assert.Matches("-([2-9]|[1-9][0-9]+)\"?$", info.ETag);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{ClientSession.Prefix}/videos/{videoId}/playback");
        request.Headers.Range = new RangeHeaderValue(0, 65535);
        using var start = await client.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.PartialContent, start.StatusCode);
        var header = Encoding.ASCII.GetString(await start.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        var moov = header.IndexOf("moov", StringComparison.Ordinal);
        Assert.True(moov >= 0 && moov < header.IndexOf("mdat", StringComparison.Ordinal), "The moov atom must come first (fast start).");

        Assert.Equal("video/mp4", start.Content.Headers.ContentType?.MediaType);
        Assert.Equal(info.SizeBytes, start.Content.Headers.ContentRange?.Length);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Interrupted_rendition_uploads_are_reclaimed_on_retry_or_deletion(bool abortFails, bool deleteAfterRestart)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddHttpForwarder();
        using var transport = new HttpMessageInvoker(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        await using var proxy = builder.Build();
        var forwarder = proxy.Services.GetRequiredService<IHttpForwarder>();
        proxy.Run(async context =>
        {
            if (context.Request.Query.ContainsKey("uploadId") &&
                (HttpMethods.IsPost(context.Request.Method) || (abortFails && HttpMethods.IsDelete(context.Request.Method))))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            await forwarder.SendAsync(context, objectStore.Endpoint.ToString(), transport, ForwarderRequestConfig.Empty, HttpTransformer.Empty);
        });
        await proxy.StartAsync(cancellationToken);

        await using var factory = await CreateThroughProxyAsync(proxy.Urls.Single());
        var (client, videoId) = await SeedPendingClipAsync(factory);
        using var _ = client;
        var context = new StepExecutionContext { CancellationToken = cancellationToken };
        var inspect = factory.Services.GetRequiredService<InspectVideoStep>();
        inspect.Data.VideoId = videoId;
        await inspect.RunAsync(context);
        Assert.Null(inspect.Data.RejectionReason);
        var finish = factory.Services.GetRequiredService<FinishIntakeStep>();
        finish.Data = inspect.Data;

        if (abortFails)
        {
            var error = await Assert.ThrowsAsync<AggregateException>(() => finish.RunAsync(context));
            Assert.All(error.InnerExceptions, ex => Assert.Equal(HttpStatusCode.Forbidden, Assert.IsType<AmazonS3Exception>(ex).StatusCode));
        }
        else
        {
            var error = await Assert.ThrowsAsync<AmazonS3Exception>(() => finish.RunAsync(context));
            Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        }
        var video = await ManagementSession.JsonAsync(await client.GetAsync($"/videos/{videoId}"));
        Assert.Equal("pending", video.GetProperty("inspectionState").GetString());
        var store = factory.Services.GetRequiredService<ObjectStore>();
        var playbackKey = MediaIntakeWorkflow.PlaybackKey(videoId);
        Assert.Null(await store.GetInfoAsync(playbackKey, cancellationToken));

        using var s3 = new AmazonS3Client(
            new BasicAWSCredentials(RustFsFixture.AccessKey, RustFsFixture.SecretKey),
            new AmazonS3Config { ServiceURL = objectStore.Endpoint.ToString(), ForcePathStyle = true, AuthenticationRegion = "us-east-1" });
        var request = new ListMultipartUploadsRequest { BucketName = store.Bucket, Prefix = playbackKey };
        var uploads = await s3.ListMultipartUploadsAsync(request, cancellationToken);
        Assert.Equal(abortFails ? 1 : 0, uploads.MultipartUploads?.Count ?? 0);
        if (!abortFails)
        {
            return;
        }

        await using var resumed = new PlatformFactory(factory.Dependencies with { ObjectStoreEndpoint = objectStore.Endpoint },
            new Dictionary<string, string?>
            {
                ["Herberger:Workflows:Enabled"] = "false",
                ["Herberger:ObjectDeletions:SweepEnabled"] = "false",
            });
        var resumedStore = resumed.Services.GetRequiredService<ObjectStore>();
        if (deleteAfterRestart)
        {
            using var admin = await ManagementSession.SignInAsync(resumed, await Seed.MemberAsync(resumed, "Ada Admin", true));
            using var deleted = await admin.SendAsync(HttpMethod.Delete, $"/videos/{videoId}", ifMatch: 1);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            Assert.Equal(0, await resumed.Services.GetRequiredService<ObjectDeletions>().DrainAsync(cancellationToken));
            Assert.Null(await resumedStore.GetInfoAsync(playbackKey, cancellationToken));
        }
        else
        {
            var retry = resumed.Services.GetRequiredService<FinishIntakeStep>();
            retry.Data = finish.Data;
            Assert.True((await retry.RunAsync(context)).Proceed);
            Assert.NotNull(await resumedStore.GetInfoAsync(playbackKey, cancellationToken));
        }

        uploads = await s3.ListMultipartUploadsAsync(request, cancellationToken);
        Assert.Empty(uploads.MultipartUploads ?? []);
    }

    [Fact]
    public async Task An_unsupported_codec_is_rejected_with_a_reason_and_next_step()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateClipAsync("mkv", "-c:v", "mpeg4");

        var completed = await client.UploadVideoAsync(matchId, "old-camera.mkv", clip);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var video = await WaitForInspectionAsync(client, videoId);

        Assert.Equal("rejected", video.GetProperty("inspectionState").GetString());
        var reason = video.GetProperty("rejectionReason").GetString();
        Assert.Contains("Unsupported codec", reason, StringComparison.Ordinal);
        Assert.Contains("import the video through the Client", reason, StringComparison.Ordinal);
        Assert.DoesNotContain("media/", reason, StringComparison.Ordinal);
        Assert.Equal("mpeg4", video.GetProperty("videoCodec").GetString());
        Assert.Null(await Seed.QueryAsync<string?>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId }));
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"/videos/{videoId}/playback")).StatusCode);
    }

    [Fact]
    public async Task A_file_that_is_not_video_is_rejected()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;

        var completed = await client.UploadVideoAsync(matchId, "notes.mkv", Encoding.UTF8.GetBytes("these are not the frames you are looking for"));
        var video = await WaitForInspectionAsync(client, (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid());

        Assert.Equal("rejected", video.GetProperty("inspectionState").GetString());
        Assert.Equal(MediaAcceptance.UnreadableReason, video.GetProperty("rejectionReason").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Repeated_processing_timeouts_reject_the_video_with_a_next_step(bool duringInspection)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddHttpForwarder();
        using var transport = new HttpMessageInvoker(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        await using var proxy = builder.Build();
        var forwarder = proxy.Services.GetRequiredService<IHttpForwarder>();
        var stalled = false;
        proxy.Run(async context =>
        {
            if (Volatile.Read(ref stalled) && HttpMethods.IsGet(context.Request.Method) &&
                context.Request.Path.Value?.EndsWith("/source", StringComparison.Ordinal) == true)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
                return;
            }

            await forwarder.SendAsync(context, objectStore.Endpoint.ToString(), transport, ForwarderRequestConfig.Empty, HttpTransformer.Empty);
        });
        await proxy.StartAsync(cancellationToken);
        await using var factory = await CreateThroughProxyAsync(proxy.Urls.Single(), timeoutSeconds: "2");
        var (client, videoId) = await SeedPendingClipAsync(factory);
        using var _ = client;
        var inspect = factory.Services.GetRequiredService<InspectVideoStep>();
        inspect.Data.VideoId = videoId;
        var finish = factory.Services.GetRequiredService<FinishIntakeStep>();
        finish.Data = inspect.Data;
        var context = new StepExecutionContext { CancellationToken = cancellationToken };
        if (!duringInspection)
        {
            await inspect.RunAsync(context);
            Assert.Null(inspect.Data.RejectionReason);
            Assert.NotNull(inspect.Data.Properties);
        }

        Volatile.Write(ref stalled, true);
        StepBodyAsync step = duringInspection ? inspect : finish;
        for (var i = 0; i < 2; i++)
        {
            var retry = await step.RunAsync(context);
            Assert.False(retry.Proceed);
            context = new StepExecutionContext { CancellationToken = cancellationToken, PersistenceData = retry.PersistenceData };
            Assert.Equal("pending", (await ManagementSession.JsonAsync(await client.GetAsync($"/videos/{videoId}")))
                .GetProperty("inspectionState").GetString());
        }

        Assert.True((await step.RunAsync(context)).Proceed);
        if (duringInspection)
        {
            await finish.RunAsync(new StepExecutionContext { CancellationToken = cancellationToken });
        }

        var video = await ManagementSession.JsonAsync(await client.GetAsync($"/videos/{videoId}"));
        Assert.Equal("rejected", video.GetProperty("inspectionState").GetString());
        Assert.Equal(MediaIntakeWorkflow.ProcessingTimedOutReason, video.GetProperty("rejectionReason").GetString());
        Assert.Contains("upload a shorter clip", video.GetProperty("rejectionReason").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Intake_retries_an_interrupted_source_read_without_rejecting_the_video()
    {
        await using var relay = new TcpRelay(objectStore.Endpoint);
        await using var factory = await CreateThroughRelayAsync(relay);
        var (client, videoId) = await SeedPendingClipAsync(factory);
        using var _ = client;
        var cancellationToken = TestContext.Current.CancellationToken;
        var host = factory.Services.GetRequiredService<IWorkflowHost>();
        var persistence = factory.Services.GetRequiredService<IPersistenceProvider>();
        await host.StartAsync(cancellationToken);
        try
        {
            relay.RejectNewConnections = true;
            var instanceId = await host.StartWorkflow(MediaIntakeWorkflow.Name, 1, new MediaIntakeData { VideoId = videoId }, videoId.ToString("N"));
            var deadline = DateTime.UtcNow + _intakeTimeout;
            while (true)
            {
                var workflow = await persistence.GetWorkflowInstance(instanceId, cancellationToken);
                var video = await ManagementSession.JsonAsync(await client.GetAsync($"/videos/{videoId}"));
                Assert.Equal("pending", video.GetProperty("inspectionState").GetString());
                if (workflow.ExecutionPointers.Any(pointer => pointer.StepId == 0 && pointer.RetryCount > 0))
                {
                    break;
                }

                Assert.True(DateTime.UtcNow < deadline, "Inspection did not schedule a retry after the source read failed.");
                await Task.Delay(250, cancellationToken);
            }

            relay.RejectNewConnections = false;
            Assert.Equal("accepted", (await WaitForInspectionAsync(client, videoId)).GetProperty("inspectionState").GetString());
            Assert.Equal(1, await IntakeWorkflowsAsync(factory, videoId));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/videos/{videoId}/playback")).StatusCode);
        }
        finally
        {
            host.Stop();
        }
    }

    [Fact]
    public async Task Preparation_leaves_the_video_pending_if_the_source_becomes_unreachable_after_inspection()
    {
        await using var relay = new TcpRelay(objectStore.Endpoint);
        await using var factory = await CreateThroughRelayAsync(relay);
        var (client, videoId) = await SeedPendingClipAsync(factory);
        using var _ = client;
        var context = new StepExecutionContext { CancellationToken = TestContext.Current.CancellationToken };
        var inspect = factory.Services.GetRequiredService<InspectVideoStep>();
        inspect.Data.VideoId = videoId;
        await inspect.RunAsync(context);
        Assert.NotNull(inspect.Data.Properties);
        Assert.Null(inspect.Data.RejectionReason);
        var finish = factory.Services.GetRequiredService<FinishIntakeStep>();
        finish.Data = inspect.Data;

        relay.RejectNewConnections = true;
        for (var i = 0; i < 3; i++)
        {
            await Assert.ThrowsAsync<IOException>(() => finish.RunAsync(context));
        }
        var video = await ManagementSession.JsonAsync(await client.GetAsync($"/videos/{videoId}"));
        Assert.Equal("pending", video.GetProperty("inspectionState").GetString());

        relay.RejectNewConnections = false;
        await finish.RunAsync(context);
        Assert.Equal("accepted", (await WaitForInspectionAsync(client, videoId)).GetProperty("inspectionState").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/videos/{videoId}/playback")).StatusCode);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(6, 2)]
    public async Task Media_process_concurrency_respects_configuration_without_exceeding_two(int configuredLimit, int expectedConcurrency)
    {
        using var supervisor = new FfmpegSupervisor(
            Options.Create(new MediaLimits { MaxConcurrentProcesses = configuredLimit }), NullLogger<FfmpegSupervisor>.Instance);
        string[] arguments = ["-hide_banner", "-f", "lavfi", "-i", "testsrc=size=640x480:rate=25", "-t", "3", "-f", "null", "-"];

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => supervisor.RunAsync(FfmpegSupervisor.Ffmpeg, arguments, TestContext.Current.CancellationToken)));

        Assert.All(outcomes, o => Assert.True(o.Succeeded, o.StandardError));
        Assert.Equal(expectedConcurrency, supervisor.MaxObservedConcurrency);
    }

    [Fact]
    public async Task Concurrent_intakes_share_the_two_process_limit()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Media:MaxConcurrentProcesses"] = "6" });
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");

        var videoIds = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            videoIds.Add((await ManagementSession.JsonAsync(await client.UploadVideoAsync(matchId, $"game-{i}.mkv", clip))).GetProperty("videoId").GetGuid());
        }

        foreach (var videoId in videoIds)
        {
            Assert.Equal("accepted", (await WaitForInspectionAsync(client, videoId)).GetProperty("inspectionState").GetString());
        }

        Assert.InRange(factory.Services.GetRequiredService<FfmpegSupervisor>().MaxObservedConcurrency, 1, 2);
    }

    [Fact]
    public async Task Repeated_and_concurrent_starts_schedule_one_intake_per_video()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var intake = factory.Services.GetRequiredService<MediaIntake>();
        var cancellationToken = TestContext.Current.CancellationToken;

        var completed = await client.UploadVideoAsync(matchId, "game.mkv", UploadSessionTests.Bytes(100, 1));
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        using var repeat = new HttpRequestMessage(HttpMethod.Post, completed.RequestMessage!.RequestUri);
        using var again = await client.Client.SendAsync(repeat, cancellationToken);
        var starts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => intake.EnsureStartedAsync(videoId, cancellationToken)));

        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        Assert.DoesNotContain(true, starts);
        Assert.Equal(1, await IntakeWorkflowsAsync(factory, videoId));

        var unscheduled = await MediaSeed.PendingVideoAsync(factory, matchId, (await Seed.QueryAsync<Guid>(factory, "SELECT uploaded_by FROM app.video WHERE id = @videoId", new { videoId })));
        var racing = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => intake.EnsureStartedAsync(unscheduled, cancellationToken)));

        Assert.Single(racing, started => started);
        Assert.Equal(1, await IntakeWorkflowsAsync(factory, unscheduled));
    }

    [Fact]
    public async Task Recovery_passes_a_failed_candidate_and_retries_it_on_the_next_pass()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" });
        var (coach, matchId) = await UploadSessionTests.CoachAndMatchAsync(factory);
        const int videoCount = 102;
        for (var i = 0; i < videoCount; i++)
        {
            await MediaSeed.PendingVideoAsync(factory, matchId, coach.Id);
        }

        var cancellationToken = TestContext.Current.CancellationToken;
        var database = factory.Services.GetRequiredService<PlatformDatabase>();
        var firstPage = await database.ReadAsync(
            s => new ListUnstartedIntakesQuery(MediaIntakeWorkflow.Name, 100).ExecuteAsync(s, cancellationToken), cancellationToken);
        Assert.Equal(100, firstPage.Count);
        var oldest = await Seed.QueryAsync<Guid>(factory,
            "SELECT id FROM app.video WHERE match_id = @matchId ORDER BY created_at, id LIMIT 1", new { matchId });
        var last = await Seed.QueryAsync<Guid>(factory,
            "SELECT id FROM app.video WHERE match_id = @matchId ORDER BY created_at DESC, id DESC LIMIT 1", new { matchId });
        await Seed.ExecuteAsync(factory, $"""
            CREATE FUNCTION app.reject_oldest_intake() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW."Reference" = '{oldest:N}' THEN
                    RAISE EXCEPTION 'Test intake start failure';
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER reject_oldest_intake BEFORE INSERT ON wfc."Workflow"
                FOR EACH ROW EXECUTE FUNCTION app.reject_oldest_intake();
            """);

        var intake = factory.Services.GetRequiredService<MediaIntake>();
        Assert.Equal(videoCount - 1, await intake.RecoverAsync(cancellationToken));
        Assert.Equal(0, await IntakeWorkflowsAsync(factory, oldest));
        Assert.Equal(1, await IntakeWorkflowsAsync(factory, last));

        await Seed.ExecuteAsync(factory, """DROP TRIGGER reject_oldest_intake ON wfc."Workflow";""");
        Assert.Equal(1, await intake.RecoverAsync(cancellationToken));
        Assert.Equal(1, await IntakeWorkflowsAsync(factory, oldest));
        Assert.Equal(0, await intake.RecoverAsync(cancellationToken));
    }

    [Fact]
    public async Task A_pending_video_whose_intake_was_never_scheduled_is_inspected_without_a_restart()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var cancellationToken = TestContext.Current.CancellationToken;
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");
        var uploadedBy = await Seed.QueryAsync<Guid>(factory, "SELECT created_by FROM app.match WHERE id = @matchId", new { matchId });

        // The completion committed the video, then the Platform stopped before scheduling its intake.
        var videoId = await MediaSeed.PendingVideoAsync(factory, matchId, uploadedBy);
        var store = await MediaSeed.StoreAsync(factory);
        await store.PutAsync($"media/{videoId:N}/source", new MemoryStream(clip), "video/x-matroska", cancellationToken);
        var doneInspected = await MediaSeed.PendingVideoAsync(factory, matchId, uploadedBy);
        await Seed.ExecuteAsync(factory, "UPDATE app.video SET inspection_state = 'rejected', rejection_reason = 'x' WHERE id = @doneInspected", new { doneInspected });
        var deleted = await MediaSeed.PendingVideoAsync(factory, matchId, uploadedBy);
        await Seed.ExecuteAsync(factory, "UPDATE app.video SET deleted_at = @now WHERE id = @deleted", new { deleted, now = PlatformFactory.Start });

        var deadline = DateTime.UtcNow + _intakeTimeout;
        while (await Seed.QueryAsync<string>(factory, "SELECT inspection_state FROM app.video WHERE id = @videoId", new { videoId }) == "pending")
        {
            Assert.True(DateTime.UtcNow < deadline, "The unscheduled intake was never started.");
            factory.Time.Advance(StartupReconciler.RecoveryInterval);
            await Task.Delay(250, cancellationToken);
        }

        Assert.Equal("accepted", await Seed.QueryAsync<string>(factory, "SELECT inspection_state FROM app.video WHERE id = @videoId", new { videoId }));
        Assert.Equal(1, await IntakeWorkflowsAsync(factory, videoId));
        Assert.Equal(0, await IntakeWorkflowsAsync(factory, doneInspected));
        Assert.Equal(0, await IntakeWorkflowsAsync(factory, deleted));
    }

    private static Task<long> IntakeWorkflowsAsync(PlatformFactory factory, Guid videoId) =>
        Seed.QueryAsync<long>(
            factory,
            "SELECT count(*) FROM wfc.\"Workflow\" WHERE \"WorkflowDefinitionId\" = @name AND \"Reference\" = @reference",
            new { name = MediaIntakeWorkflow.Name, reference = videoId.ToString("N") });

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    private Task<PlatformFactory> CreateThroughRelayAsync(TcpRelay relay) => CreateThroughProxyAsync(relay.Endpoint.ToString());

    private Task<PlatformFactory> CreateThroughProxyAsync(string endpoint, string? timeoutSeconds = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Herberger:ObjectStore:Endpoint"] = endpoint,
            ["Herberger:Workflows:Enabled"] = "false",
        };
        if (timeoutSeconds is not null)
        {
            settings["Herberger:Media:ProcessTimeoutSeconds"] = timeoutSeconds;
        }

        return PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), settings);
    }

    private static async Task<(ClientSession Client, Guid VideoId)> SeedPendingClipAsync(PlatformFactory factory)
    {
        var (coach, matchId) = await UploadSessionTests.CoachAndMatchAsync(factory);
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");
        var store = factory.Services.GetRequiredService<ObjectStore>();
        var videoId = await MediaSeed.PendingVideoAsync(factory, matchId, coach.Id);
        using var content = new MemoryStream(clip);
        await store.PutAsync($"media/{videoId:N}/source", content, "video/x-matroska", TestContext.Current.CancellationToken);
        return (await ClientSession.SignInAsync(factory, coach), videoId);
    }

    private static async Task<System.Text.Json.JsonElement> WaitForInspectionAsync(ClientSession client, Guid videoId)
    {
        var deadline = DateTime.UtcNow + _intakeTimeout;
        while (true)
        {
            var video = await ManagementSession.JsonAsync(await client.GetAsync($"/videos/{videoId}"));
            if (video.GetProperty("inspectionState").GetString() != "pending")
            {
                return video;
            }

            Assert.True(DateTime.UtcNow < deadline, $"Video {videoId} was still pending after {_intakeTimeout}.");
            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>A two-second 320×240 test pattern at 25 fps, encoded with the given arguments.</summary>
    private static async Task<byte[]> GenerateClipAsync(string extension, params string[] codec)
    {
        var path = Path.Combine(Path.GetTempPath(), $"herberger-{Guid.NewGuid():N}.{extension}");
        try
        {
            var start = new ProcessStartInfo(FfmpegSupervisor.Ffmpeg)
            {
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var argument in new[] { "-hide_banner", "-f", "lavfi", "-i", "testsrc=size=320x240:rate=25", "-t", "2" }.Concat(codec).Append(path))
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start)!;
            var errors = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(process.ExitCode == 0, errors);
            return await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
