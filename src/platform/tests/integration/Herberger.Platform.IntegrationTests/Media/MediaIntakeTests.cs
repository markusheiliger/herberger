using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Herberger.Platform.Api.Uploads;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Processing;
using Herberger.Platform.Processing.Media;
using Herberger.Platform.Processing.Workflows;
using Herberger.Platform.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;
using WorkflowCore.Interface;
using Yarp.ReverseProxy.Forwarder;

namespace Herberger.Platform.IntegrationTests.Media;

/// <summary>
/// Platform-side inspection and preparation of uploaded video with real FFmpeg (research R10; FR-024, FR-025).
/// The clips are generated at test time, so no media files live in the repository.
/// </summary>
[Collection(DependenciesCollection.Name)]
public sealed class MediaIntakeTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    private static readonly TimeSpan _intakeTimeout = TimeSpan.FromSeconds(90);

    [Fact]
    public async Task Source_relay_and_fallback_probe_do_not_export_private_destinations()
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
        var clients = factory.Services.GetRequiredService<IHttpClientFactory>();
        var key = $"private/{Guid.NewGuid():N}.mp4";
        var bytes = new byte[] { 1, 2, 3 };
        using var content = new MemoryStream(bytes);
        await store.PutAsync(key, content, "video/mp4", ct);
        var target = await store.GetPresignedReadUrlAsync(key);
        logs.Entries.Clear();
        traces.Entries.Clear();

        var relay = new MediaSourceRead(target, clients);
        var timedOut = await relay.RunAsync(async relayUrl =>
        {
            using var client = clients.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, relayUrl);
            request.Headers.Range = new RangeHeaderValue(1, 2);
            using var response = await client.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
            Assert.Equal(bytes[1..], await response.Content.ReadAsByteArrayAsync(ct));
            Assert.Contains(traces.Entries, entry => entry.Contains(relayUrl, StringComparison.Ordinal));
            return new ProcessOutcome(0, "", "", TimedOut: true);
        }, ct);

        // A tool timeout is distinguished from an unavailable source by a successful one-byte probe.
        await Assert.ThrowsAsync<MediaSourceRead.MediaToolTimeoutException>(
            () => MediaSourceRead.RequireAvailableAsync(timedOut, target, clients, ct));

        foreach (var entry in logs.Entries.Concat(traces.Entries))
        {
            Assert.DoesNotContain(target, entry, StringComparison.Ordinal);
            Assert.DoesNotContain(key, entry, StringComparison.Ordinal);
            Assert.DoesNotContain("X-Amz-Signature", entry, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pending_upload_is_inspected_once_after_restart_and_submission_retry(bool alreadySubmitted)
    {
        PlatformDependencies dependencies;
        SeededMember coach;
        Guid videoId;
        await using (var before = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" }))
        {
            dependencies = before.Dependencies;
            Guid matchId;
            (coach, matchId) = await UploadSessionTests.CoachAndMatchAsync(before);
            using var client = await ClientSession.SignInAsync(before, coach);
            using var completed = await client.UploadVideoAsync(matchId, "invalid.mkv", "not a video"u8.ToArray());
            Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
            videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
            Assert.Null(await Seed.QueryAsync<string?>(before, "SELECT intake_workflow_id FROM app.video WHERE id = @videoId", new { videoId }));

            if (alreadySubmitted)
            {
                var host = before.Services.GetRequiredService<IWorkflowHost>();
                await host.StartWorkflow(MediaIntakeWorkflow.Name, 1, new MediaIntakeData { VideoId = videoId }, videoId.ToString("N"));
            }
            else
            {
                await Seed.ExecuteAsync(before,
                    """
                    CREATE FUNCTION app.fail_intake_submission() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN RAISE EXCEPTION 'synthetic intake submission failure'; END;
                    $$;
                    CREATE TRIGGER fail_intake_submission BEFORE INSERT ON wfc."Workflow"
                    FOR EACH ROW EXECUTE FUNCTION app.fail_intake_submission();
                    """);
            }
        }

        await using var after = new PlatformFactory(dependencies);
        using var resumed = await ClientSession.SignInAsync(after, coach);
        if (!alreadySubmitted)
        {
            await AnalysisDriver.WaitForAsync(async () => await Seed.QueryAsync<bool>(after,
                "SELECT intake_not_before > @start FROM app.video WHERE id = @videoId", new { videoId, start = PlatformFactory.Start }));
            await Seed.ExecuteAsync(after, """DROP TRIGGER fail_intake_submission ON wfc."Workflow";""");
            after.Time.Advance(TimeSpan.FromSeconds(5));
        }

        var inspected = await WaitForInspectionAsync(resumed, videoId);
        Assert.Equal("rejected", inspected.GetProperty("inspectionState").GetString());
        Assert.Equal(1L, await Seed.QueryAsync<long>(after,
            """SELECT count(*) FROM wfc."Workflow" WHERE "Reference" = @reference""", new { reference = videoId.ToString("N") }));
    }

    [Fact]
    public async Task Restart_reclaims_orphaned_playback_scratch_and_resumes_intake()
    {
        var ct = TestContext.Current.CancellationToken;
        var scratch = Directory.CreateTempSubdirectory("herberger-media-test-");
        try
        {
            PlatformDependencies dependencies;
            SeededMember coach;
            Guid videoId;
            var orphan = Path.Combine(scratch.FullName, $"{Guid.NewGuid():N}.mp4");
            var pendingOrphan = Path.Combine(scratch.FullName, $"{Guid.NewGuid():N}.pending");
            await using (var before = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
                new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" }))
            {
                dependencies = before.Dependencies;
                Guid matchId;
                (coach, matchId) = await UploadSessionTests.CoachAndMatchAsync(before);
                using var client = await ClientSession.SignInAsync(before, coach);
                var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");
                using var completed = await client.UploadVideoAsync(matchId, "restart.mkv", clip);
                Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
                videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
                await File.WriteAllBytesAsync(orphan, "partial rendition left by a killed process"u8.ToArray(), ct);
                await File.WriteAllBytesAsync(pendingOrphan, [], ct);
                File.SetLastWriteTimeUtc(pendingOrphan, before.Time.GetUtcNow().UtcDateTime);
            }

            var unrelated = Path.Combine(scratch.FullName, "unrelated.mp4");
            await File.WriteAllBytesAsync(unrelated, "not platform scratch"u8.ToArray(), ct);
            var active = Path.Combine(scratch.FullName, $"{Guid.NewGuid():N}.mp4");
            await using var owner = new FileStream(active, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            var activePending = Path.Combine(scratch.FullName, $"{Guid.NewGuid():N}.pending");
            await using var after = new PlatformFactory(dependencies, configureServices: services =>
                services.AddSingleton(sp => new MediaPreparer(sp.GetRequiredService<IMediaProcessRunner>(), sp.GetRequiredService<IHttpClientFactory>())
                {
                    ScratchDirectory = scratch.FullName,
                }));
            await using (var pendingOwner = new FileStream(activePending, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                File.SetLastWriteTimeUtc(activePending, after.Time.GetUtcNow().UtcDateTime);
                using var resumed = await ClientSession.SignInAsync(after, coach);
                Assert.Equal("accepted", (await WaitForInspectionAsync(resumed, videoId)).GetProperty("inspectionState").GetString());
                await AnalysisDriver.WaitForAsync(() => Task.FromResult(!File.Exists(orphan)));
                Assert.True(File.Exists(pendingOrphan));

                after.Time.Advance(TimeSpan.FromMinutes(1));
                await AnalysisDriver.WaitForAsync(() => Task.FromResult(!File.Exists(pendingOrphan)));
                Assert.True(File.Exists(activePending));
                using var playback = await resumed.GetAsync($"/videos/{videoId}/playback");
                Assert.Equal(HttpStatusCode.OK, playback.StatusCode);
                Assert.Equal(MediaPreparer.PlaybackContentType, playback.Content.Headers.ContentType?.MediaType);
            }

            after.Time.Advance(TimeSpan.FromMinutes(1));
            await AnalysisDriver.WaitForAsync(() => Task.FromResult(!File.Exists(activePending)));
            Assert.True(File.Exists(active));
            Assert.True(File.Exists(unrelated));
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("mkv", "matroska", false)]
    [InlineData("mov", "mov", false)]
    [InlineData("mov", "mov", true)]
    [InlineData("mp4", "mp4", false)]
    public async Task Supported_h264_containers_are_accepted_with_a_fast_start_mp4_and_recorded_properties(
        string extension, string container, bool brandless)
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateClipAsync(extension, "-c:v", "libx264", "-pix_fmt", "yuv420p");
        if (brandless)
        {
            RemoveFileType(clip);
        }

        var completed = await client.UploadVideoAsync(matchId, $"game.{extension}", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var video = await WaitForInspectionAsync(client, videoId);

        Assert.Equal("accepted", video.GetProperty("inspectionState").GetString());
        Assert.Equal("h264", video.GetProperty("videoCodec").GetString());
        Assert.Equal(container, video.GetProperty("container").GetString());
        Assert.Equal(320, video.GetProperty("width").GetInt32());
        Assert.Equal(240, video.GetProperty("height").GetInt32());
        Assert.InRange(video.GetProperty("durationMs").GetInt64(), 1900, 2100);
        Assert.Equal(25, video.GetProperty("frameRate").GetDouble(), 0.01);

        var uploadId = await Seed.QueryAsync<Guid>(factory, "SELECT id FROM app.upload_session WHERE result_id = @videoId", new { videoId });
        using var repeated = await client.SendAsync(HttpMethod.Post, $"/matches/{matchId}/videos/uploads/{uploadId}/complete");
        Assert.Equal(HttpStatusCode.Accepted, repeated.StatusCode);
        Assert.Equal(await ManagementSession.JsonAsync(completed), await ManagementSession.JsonAsync(repeated), System.Text.Json.JsonElement.DeepEquals);

        var playbackKey = await Seed.QueryAsync<string>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId });
        Assert.Equal($"media/{videoId:N}/playback.mp4", playbackKey);
        var rendition = await UploadSessionTests.ReadObjectAsync(factory, playbackKey);
        var header = Encoding.ASCII.GetString(rendition);
        Assert.True(header.IndexOf("moov", StringComparison.Ordinal) < header.IndexOf("mdat", StringComparison.Ordinal), "The moov atom must come first (fast start).");

        var playback = await client.GetAsync($"/videos/{videoId}/playback");
        Assert.Equal(HttpStatusCode.OK, playback.StatusCode);
        Assert.Equal("video/mp4", playback.Content.Headers.ContentType?.MediaType);
        if (brandless)
        {
            var url = await factory.Services.GetRequiredService<ObjectStore>().GetPresignedReadUrlAsync(playbackKey);
            var decoded = await factory.Services.GetRequiredService<FfmpegSupervisor>().RunAsync(
                FfmpegSupervisor.Ffmpeg, ["-v", "error", "-xerror", "-i", url, "-map", "0:v:0", "-f", "null", "-"],
                TestContext.Current.CancellationToken);
            Assert.True(decoded.Succeeded, decoded.StandardError);
        }
    }

    [Fact]
    public async Task An_attached_cover_before_the_footage_is_not_used_for_playback()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateMediaAsync("mp4",
            ["-f", "lavfi", "-i", "testsrc=size=320x240:rate=25", "-f", "lavfi", "-i", "color=red:size=64x64"],
            ["-t", "2", "-map", "1:v", "-map", "0:v", "-c:v:0", "mjpeg", "-frames:v:0", "1", "-disposition:v:0", "attached_pic",
             "-c:v:1", "libx264", "-pix_fmt:v:1", "yuv420p"]);
        MoveMp4CoverBeforeTrack(clip);

        using var completed = await client.UploadVideoAsync(matchId, "covered.mp4", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var video = await WaitForInspectionAsync(client, videoId);
        Assert.Equal("accepted", video.GetProperty("inspectionState").GetString());

        var source = await Seed.QueryAsync<string>(factory, "SELECT source_key FROM app.video WHERE id = @videoId", new { videoId });
        var playback = await Seed.QueryAsync<string>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId });
        using var input = await ProbeAsync(source);
        var sourceStreams = input.RootElement.GetProperty("streams");
        Assert.Equal(2, sourceStreams.GetArrayLength());
        Assert.Equal(1, sourceStreams[0].GetProperty("disposition").GetProperty("attached_pic").GetInt32());
        Assert.Equal("h264", sourceStreams[1].GetProperty("codec_name").GetString());

        using var output = await ProbeAsync(playback);
        var footage = Assert.Single(output.RootElement.GetProperty("streams").EnumerateArray());
        Assert.Equal(0, footage.GetProperty("disposition").GetProperty("attached_pic").GetInt32());
        Assert.Equal("h264", footage.GetProperty("codec_name").GetString());
        var properties = Assert.IsType<MediaProperties>(MediaInspector.Parse(output.RootElement.GetRawText()));
        Assert.Equal(video.GetProperty("width").GetInt32(), properties.Width);
        Assert.Equal(video.GetProperty("height").GetInt32(), properties.Height);
        Assert.Equal(video.GetProperty("frameRate").GetDouble(), properties.FrameRate);
        Assert.Equal(video.GetProperty("durationMs").GetInt64(), properties.DurationMs);

        async Task<JsonDocument> ProbeAsync(string key)
        {
            var ct = TestContext.Current.CancellationToken;
            var store = factory.Services.GetRequiredService<ObjectStore>();
            var url = await store.GetPresignedReadUrlAsync(key, ObjectStore.ProcessingReadLifetime);
            var result = await factory.Services.GetRequiredService<FfmpegSupervisor>().RunAsync(
                FfmpegSupervisor.Ffprobe, ["-v", "error", "-show_format", "-show_streams", "-of", "json", url], ct);
            Assert.True(result.Succeeded, result.StandardError);
            return JsonDocument.Parse(result.StandardOutput);
        }
    }

    [Theory]
    [InlineData("3gp", "libx264", "h264", "3gp")]
    [InlineData("3gp", "libx264", "h264", "unknown")]
    [InlineData("webm", "libvpx", "vp8", "webm")]
    public async Task Unsupported_containers_are_rejected_even_when_named_mp4(string container, string encoder, string codec, string detected)
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateClipAsync(container, "-c:v", encoder, "-pix_fmt", "yuv420p");
        if (detected == "unknown")
        {
            RemoveFileType(clip);
        }

        using var completed = await client.UploadVideoAsync(matchId, "camera.mp4", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var video = await WaitForInspectionAsync(client, videoId);

        Assert.Equal("rejected", video.GetProperty("inspectionState").GetString());
        Assert.Equal(detected, video.GetProperty("container").GetString());
        Assert.Equal(codec, video.GetProperty("videoCodec").GetString());
        var reason = video.GetProperty("rejectionReason").GetString();
        Assert.Contains("Unsupported file format", reason, StringComparison.Ordinal);
        Assert.Contains("Import the video through the Client", reason, StringComparison.Ordinal);
        Assert.Null(await Seed.QueryAsync<string?>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId }));

        using var analysis = await client.SendAsync(HttpMethod.Post, $"/videos/{videoId}/analyses");
        Assert.Equal(HttpStatusCode.Conflict, analysis.StatusCode);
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
    public async Task A_supported_clip_exceeding_the_resolution_limit_is_rejected()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Media:MaxWidth"] = "160" });
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");

        using var completed = await client.UploadVideoAsync(matchId, "game.mkv", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var video = await WaitForInspectionAsync(client, videoId);

        Assert.Equal("rejected", video.GetProperty("inspectionState").GetString());
        Assert.Equal(320, video.GetProperty("width").GetInt32());
        var reason = video.GetProperty("rejectionReason").GetString();
        Assert.Contains("resolution is above 160", reason, StringComparison.Ordinal);
        Assert.Contains("Import the video through the Client", reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_supported_clip_exceeding_a_short_duration_limit_is_rejected_with_the_exact_limit()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Media:MaxDurationSeconds"] = "1" });
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");

        using var completed = await client.UploadVideoAsync(matchId, "game.mkv", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var video = await WaitForInspectionAsync(client, videoId);

        Assert.Equal("rejected", video.GetProperty("inspectionState").GetString());
        var reason = video.GetProperty("rejectionReason").GetString();
        Assert.Contains("longer than 1 second.", reason, StringComparison.Ordinal);
        Assert.Contains("Split it into shorter parts and upload them separately.", reason, StringComparison.Ordinal);
        using var analysis = await client.SendAsync(HttpMethod.Post, $"/videos/{videoId}/analyses");
        Assert.Equal(HttpStatusCode.Conflict, analysis.StatusCode);
    }

    [Fact]
    public async Task Footage_without_verifiable_metadata_does_not_become_available_for_analysis()
    {
        await using var dependencies = await CreateAsync();
        await using var factory = new PlatformFactory(dependencies.Dependencies, configureServices: services =>
            services.AddSingleton<IMediaProcessRunner>(s => new IncompleteProbe(s.GetRequiredService<FfmpegSupervisor>())));
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateClipAsync("mp4", "-c:v", "libx264", "-pix_fmt", "yuv420p");

        using var completed = await client.UploadVideoAsync(matchId, "unverifiable.mp4", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var video = await WaitForInspectionAsync(client, videoId);

        Assert.Equal("rejected", video.GetProperty("inspectionState").GetString());
        Assert.Equal(MediaAcceptance.UnverifiedPropertiesReason, video.GetProperty("rejectionReason").GetString());
        Assert.Null(await Seed.QueryAsync<string?>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId }));
        using var analysis = await client.SendAsync(HttpMethod.Post, $"/videos/{videoId}/analyses");
        Assert.Equal(HttpStatusCode.Conflict, analysis.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_that_is_not_video_is_rejected(bool noisyProbe)
    {
        await using var dependencies = await CreateAsync();
        await using var factory = new PlatformFactory(dependencies.Dependencies, configureServices: services =>
        {
            if (noisyProbe)
            {
                services.AddSingleton<IMediaProcessRunner>(s => new NoisyProcessFailure(
                    s.GetRequiredService<FfmpegSupervisor>(), FfmpegSupervisor.Ffprobe,
                    () => $"[http @ 0x123] {new string('x', 8192)} HTTP error 416\r\ninput: Invalid data found when processing input"));
            }
        });
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;

        var completed = await client.UploadVideoAsync(matchId, "notes.mkv", Encoding.UTF8.GetBytes("these are not the frames you are looking for"));
        var video = await WaitForInspectionAsync(client, (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid());

        Assert.Equal("rejected", video.GetProperty("inspectionState").GetString());
        Assert.Equal(MediaAcceptance.UnreadableReason, video.GetProperty("rejectionReason").GetString());
    }

    [Theory]
    [InlineData(FfmpegSupervisor.Ffprobe, InspectVideoStep.InspectionTimeoutReason)]
    [InlineData(FfmpegSupervisor.Ffmpeg, FinishIntakeStep.PreparationTimeoutReason)]
    public async Task A_tool_timeout_with_a_readable_source_rejects_with_a_corrective_action(string tool, string reason)
    {
        await using var dependencies = await CreateAsync();
        await using var factory = new PlatformFactory(dependencies.Dependencies, configureServices: services =>
            services.AddSingleton<IMediaProcessRunner>(s => new TimingOutProcess(s.GetRequiredService<FfmpegSupervisor>(), tool, () => true)));
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateClipAsync("mp4", "-c:v", "libx264", "-pix_fmt", "yuv420p");

        using var completed = await client.UploadVideoAsync(matchId, "times-out.mp4", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var video = await WaitForInspectionAsync(client, videoId);
        Assert.Equal("rejected", video.GetProperty("inspectionState").GetString());
        Assert.Equal(reason, video.GetProperty("rejectionReason").GetString());
        Assert.Null(await Seed.QueryAsync<string?>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId }));
    }

    [Theory]
    [InlineData(FfmpegSupervisor.Ffmpeg, "Error writing trailer: No space left on device")]
    [InlineData(FfmpegSupervisor.Ffmpeg, "[out#0/mp4 @ 0x123] Error closing file: Disk quota exceeded")]
    [InlineData(FfmpegSupervisor.Ffmpeg, "[tcp @ 0x123] Connection refused")]
    [InlineData(FfmpegSupervisor.Ffprobe, "[https @ 0x123] HTTP error 503 Service Unavailable")]
    [InlineData(FfmpegSupervisor.Ffprobe, "https://storage.invalid/{padding}: Connection reset by peer")]
    public async Task A_late_transport_or_scratch_diagnostic_leaves_intake_pending_until_recovery(string tool, string stderr)
    {
        await using var dependencies = await CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var factory = new PlatformFactory(dependencies.Dependencies, configureServices: services =>
            services.AddSingleton<IMediaProcessRunner>(s => new NoisyProcessFailure(
                s.GetRequiredService<FfmpegSupervisor>(), tool, () => restored.Task.IsCompleted
                    ? null
                    : stderr.Replace("{padding}", new string('x', 8192), StringComparison.Ordinal))));
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");

        using var completed = await client.UploadVideoAsync(matchId, "remux-failure.mkv", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        await AnalysisDriver.WaitForAsync(async () =>
        {
            var instanceId = await Seed.QueryAsync<string?>(factory,
                "SELECT intake_workflow_id FROM app.video WHERE id = @videoId", new { videoId });
            if (instanceId is null)
            {
                return false;
            }

            var instance = await factory.Services.GetRequiredService<IPersistenceProvider>().GetWorkflowInstance(instanceId, ct);
            return instance.ExecutionPointers.Any(pointer => pointer.RetryCount > 0);
        });
        using var pending = await client.GetAsync($"/videos/{videoId}");
        Assert.Equal("pending", (await ManagementSession.JsonAsync(pending)).GetProperty("inspectionState").GetString());
        Assert.Null(await Seed.QueryAsync<string?>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId }));

        restored.SetResult();
        Assert.Equal("accepted", (await WaitForInspectionAsync(client, videoId)).GetProperty("inspectionState").GetString());
        using var playback = await client.GetAsync($"/videos/{videoId}/playback");
        Assert.Equal(HttpStatusCode.OK, playback.StatusCode);
        Assert.Equal(MediaPreparer.PlaybackContentType, playback.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task An_inspectable_video_with_audio_that_cannot_be_remuxed_is_rejected()
    {
        await using var dependencies = await CreateAsync();
        // Let inspection accept WMAv2 so the actual MP4 muxer, which cannot stream-copy it, rejects the input.
        await using var factory = new PlatformFactory(dependencies.Dependencies, configureServices: services =>
            services.PostConfigure<MediaLimits>(limits => limits.AcceptedAudioCodecs.Add("wmav2")));
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateMediaAsync("mkv",
            ["-f", "lavfi", "-i", "testsrc=size=320x240:rate=25", "-f", "lavfi", "-i", "sine=frequency=440"],
            ["-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "wmav2"]);

        using var completed = await client.UploadVideoAsync(matchId, "unpreparable.mkv", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var rejected = await WaitForInspectionAsync(client, videoId);
        Assert.Equal("rejected", rejected.GetProperty("inspectionState").GetString());
        Assert.Equal(FinishIntakeStep.PreparationFailedReason, rejected.GetProperty("rejectionReason").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_interrupted_object_store_read_leaves_intake_pending_until_it_recovers(bool toolTimesOut)
    {
        await using var dependencies = await CreateAsync();
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");
        var cancellationToken = TestContext.Current.CancellationToken;
        var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var interrupted = 0;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddHttpForwarder();
        await using var proxy = builder.Build();
        using var transport = new HttpMessageInvoker(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var forwarder = proxy.Services.GetRequiredService<IHttpForwarder>();
        var destination = dependencies.Dependencies.ObjectStoreEndpoint.GetLeftPart(UriPartial.Authority);
        proxy.Run(async context =>
        {
            if (HttpMethods.IsGet(context.Request.Method) && context.Request.Query.ContainsKey("X-Amz-Signature") && !restored.Task.IsCompleted)
            {
                if (Interlocked.Increment(ref interrupted) == 1 && !toolTimesOut)
                {
                    context.Response.ContentLength = clip.Length;
                    await context.Response.Body.WriteAsync(clip.AsMemory(0, 16), context.RequestAborted);
                    await context.Response.Body.FlushAsync(context.RequestAborted);
                    context.Abort();
                }
                else
                {
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                }

                return;
            }

            await forwarder.SendAsync(context, destination, transport, ForwarderRequestConfig.Empty, new PreserveHostTransformer());
        });
        await proxy.StartAsync(cancellationToken);
        await using var factory = new PlatformFactory(dependencies.Dependencies with { ObjectStoreEndpoint = new Uri(Assert.Single(proxy.Urls)) },
            configureServices: services =>
            {
                if (toolTimesOut)
                {
                    services.AddSingleton<IMediaProcessRunner>(s => new TimingOutProcess(
                        s.GetRequiredService<FfmpegSupervisor>(), FfmpegSupervisor.Ffprobe, () => !restored.Task.IsCompleted));
                }
            });
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;

        using var completed = await client.UploadVideoAsync(matchId, "temporary-outage.mkv", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        await AnalysisDriver.WaitForAsync(async () =>
        {
            var instanceId = await Seed.QueryAsync<string?>(factory,
                "SELECT intake_workflow_id FROM app.video WHERE id = @videoId", new { videoId });
            if (instanceId is null)
            {
                return false;
            }

            var instance = await factory.Services.GetRequiredService<IPersistenceProvider>().GetWorkflowInstance(instanceId, cancellationToken);
            return instance.ExecutionPointers.Any(pointer => pointer.RetryCount > 0);
        });
        Assert.True(Volatile.Read(ref interrupted) > 0);
        using var pending = await client.GetAsync($"/videos/{videoId}");
        Assert.Equal("pending", (await ManagementSession.JsonAsync(pending)).GetProperty("inspectionState").GetString());
        restored.SetResult();
        Assert.Equal("accepted", (await WaitForInspectionAsync(client, videoId)).GetProperty("inspectionState").GetString());
    }

    [Theory]
    [InlineData("mkv", "matroska")]
    [InlineData("mov", "mov")]
    public async Task Stalled_container_range_body_leaves_intake_pending_until_storage_recovers(string extension, string container)
    {
        var ct = TestContext.Current.CancellationToken;
        var clip = await GenerateClipAsync(extension, "-c:v", "libx264", "-pix_fmt", "yuv420p");
        if (extension == "mov")
        {
            RemoveFileType(clip);
        }

        await using var original = await CreateAsync();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddHttpForwarder();
        await using var proxy = builder.Build();
        using var transport = new HttpMessageInvoker(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var forwarder = proxy.Services.GetRequiredService<IHttpForwarder>();
        var destination = original.Dependencies.ObjectStoreEndpoint.GetLeftPart(UriPartial.Authority);
        var stalled = new StalledRangeTransformer();
        proxy.Run(async context =>
        {
            await forwarder.SendAsync(context, destination, transport, ForwarderRequestConfig.Empty, stalled);
        });
        await proxy.StartAsync(ct);
        await using var factory = new PlatformFactory(original.Dependencies with { ObjectStoreEndpoint = new Uri(Assert.Single(proxy.Urls)) });
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;

        using var completed = await client.UploadVideoAsync(matchId, $"stalled.{extension}", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        await stalled.HeadersSent.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        factory.Time.Advance(TimeSpan.FromSeconds(5));
        await stalled.Disconnected.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
        using var pending = await client.GetAsync($"/videos/{videoId}");
        Assert.Equal("pending", (await ManagementSession.JsonAsync(pending)).GetProperty("inspectionState").GetString());

        var accepted = await WaitForInspectionAsync(client, videoId);
        Assert.Equal("accepted", accepted.GetProperty("inspectionState").GetString());
        Assert.Equal(container, accepted.GetProperty("container").GetString());
    }

    [Fact]
    public async Task A_later_tool_range_stalling_past_the_process_deadline_keeps_the_upload_pending()
    {
        var ct = TestContext.Current.CancellationToken;
        var clip = await GenerateClipAsync("mp4", "-c:v", "libx264", "-pix_fmt", "yuv420p");
        // Put a large free box before moov, so ffprobe must seek after reading the start of the object.
        var moov = 0;
        while (!clip.AsSpan(moov + 4, 4).SequenceEqual("moov"u8))
        {
            moov += BinaryPrimitives.ReadInt32BigEndian(clip.AsSpan(moov, 4));
        }

        var free = new byte[1024 * 1024];
        BinaryPrimitives.WriteInt32BigEndian(free, free.Length);
        "free"u8.CopyTo(free.AsSpan(4));
        byte[] source = [.. clip.AsSpan(0, moov), .. free, .. clip.AsSpan(moov)];

        await using var original = await CreateAsync();
        var stalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddHttpForwarder();
        await using var proxy = builder.Build();
        using var transport = new HttpMessageInvoker(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var forwarder = proxy.Services.GetRequiredService<IHttpForwarder>();
        var preserveHost = new PreserveHostTransformer();
        var destination = original.Dependencies.ObjectStoreEndpoint.GetLeftPart(UriPartial.Authority);
        proxy.Run(async context =>
        {
            if (!restored.Task.IsCompleted && HttpMethods.IsGet(context.Request.Method)
                && context.Request.Query.ContainsKey("X-Amz-Signature")
                && System.Net.Http.Headers.RangeHeaderValue.TryParse(context.Request.Headers.Range, out var ranges)
                && ranges.Ranges.Single().From is > 0 and var start)
            {
                context.Response.StatusCode = StatusCodes.Status206PartialContent;
                context.Response.Headers.ContentRange = $"bytes {start}-{source.Length - 1}/{source.Length}";
                context.Response.ContentLength = source.Length - start;
                await context.Response.StartAsync(context.RequestAborted);
                stalled.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
                return;
            }

            await forwarder.SendAsync(context, destination, transport, ForwarderRequestConfig.Empty, preserveHost);
        });
        await proxy.StartAsync(ct);
        await using var factory = new PlatformFactory(original.Dependencies with { ObjectStoreEndpoint = new Uri(Assert.Single(proxy.Urls)) },
            new Dictionary<string, string?> { ["Herberger:Media:ProcessTimeoutSeconds"] = "2" });
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        using var completed = await client.UploadVideoAsync(matchId, "stalled-seek.mp4", source);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();

        await stalled.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        await AnalysisDriver.WaitForAsync(async () =>
        {
            var instanceId = await Seed.QueryAsync<string>(factory, "SELECT intake_workflow_id FROM app.video WHERE id = @videoId", new { videoId });
            var instance = await factory.Services.GetRequiredService<IPersistenceProvider>().GetWorkflowInstance(instanceId, ct);
            return instance.ExecutionPointers.Any(pointer => pointer.RetryCount > 0);
        });
        using var pending = await client.GetAsync($"/videos/{videoId}");
        Assert.Equal("pending", (await ManagementSession.JsonAsync(pending)).GetProperty("inspectionState").GetString());
        Assert.Null(await Seed.QueryAsync<string?>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId }));

        restored.SetResult();
        Assert.Equal("accepted", (await WaitForInspectionAsync(client, videoId)).GetProperty("inspectionState").GetString());
        using var playback = await client.GetAsync($"/videos/{videoId}/playback");
        Assert.Equal(HttpStatusCode.OK, playback.StatusCode);
        Assert.Equal(MediaPreparer.PlaybackContentType, playback.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("mkv", "matroska", "Matroska prefix")]
    [InlineData("mov", "mov", "QuickTime atom header")]
    [InlineData("mov", "mov", "QuickTime movie payload")]
    public async Task Container_read_failure_keeps_private_diagnostics_out_of_workflow_retry(
        string extension, string container, string operation)
    {
        var clip = await GenerateClipAsync(extension, "-c:v", "libx264", "-pix_fmt", "yuv420p");
        if (extension == "mov")
        {
            RemoveFileType(clip);
        }

        await using var provisioned = await CreateAsync();
        var failure = new StorageRequestFailure(request => request.Method == HttpMethod.Get
            && request.Headers.Range?.Ranges.SingleOrDefault() is { From: long from, To: long to }
            && (operation switch
            {
                "Matroska prefix" => from == 0 && to == 4095,
                "QuickTime atom header" => from == 0 && to == 15,
                "QuickTime movie payload" => from > 0 && to - from > 15,
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            }), HttpStatusCode.Forbidden, "AccessDenied", includeObjectPath: true);
        using var logs = DiagnosticLogs.Create();
        await using var factory = new PlatformFactory(provisioned.Dependencies, configureServices: services =>
        {
            services.AddSingleton<HttpClientFactory>(failure);
            DiagnosticLogs.Capture(services, logs);
        });
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var session = client;
        failure.FailRequests();
        using var completed = await client.UploadVideoAsync(matchId, $"read-retry.{extension}", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var key = await Seed.QueryAsync<string>(factory, "SELECT source_key FROM app.video WHERE id = @videoId", new { videoId });

        string? persistedError = null;
        await AnalysisDriver.WaitForAsync(async () =>
        {
            persistedError = await Seed.QueryAsync<string?>(factory, """
                SELECT e."Message"
                FROM app.video v LEFT JOIN wfc."ExecutionError" e ON e."WorkflowId" = v.intake_workflow_id
                WHERE v.id = @videoId
                ORDER BY e."PersistenceId"
                LIMIT 1
                """, new { videoId });
            return persistedError is not null;
        });
        using var pending = await client.GetAsync($"/videos/{videoId}");
        Assert.Equal("pending", (await ManagementSession.JsonAsync(pending)).GetProperty("inspectionState").GetString());
        Assert.Null(await Seed.QueryAsync<string?>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId }));

        var expected = $"Media source {operation} read failed and will be retried: object-store HTTP 403";
        Assert.Equal(expected, persistedError);
        Assert.Contains(logs.Entries, entry => entry.Contains("WorkflowCore.Services.WorkflowExecutor", StringComparison.Ordinal)
            && entry.Contains(expected, StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, entry => entry.Contains(key, StringComparison.Ordinal)
            || entry.Contains("private storage diagnostic", StringComparison.Ordinal));

        failure.RestoreRequests();
        var accepted = await WaitForInspectionAsync(client, videoId);
        Assert.Equal("accepted", accepted.GetProperty("inspectionState").GetString());
        Assert.Equal(container, accepted.GetProperty("container").GetString());
        using var playback = await client.GetAsync($"/videos/{videoId}/playback");
        Assert.Equal(HttpStatusCode.OK, playback.StatusCode);
    }

    [Theory]
    [InlineData(0, "inspection")]
    [InlineData(1, "playback preparation")]
    public async Task Presign_failure_during_intake_keeps_private_diagnostics_out_of_workflow_retry(int successfulCalls, string operation)
    {
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");
        await using var provisioned = await CreateAsync();
        var failure = new PresignFailure(successfulCalls);
        using var logs = DiagnosticLogs.Create();
        await using var factory = new PlatformFactory(provisioned.Dependencies, configureServices: services =>
        {
            failure.Register(services);
            DiagnosticLogs.Capture(services, logs);
        });
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var session = client;
        using var completed = await client.UploadVideoAsync(matchId, "presign-retry.mkv", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var key = await Seed.QueryAsync<string>(factory, "SELECT source_key FROM app.video WHERE id = @videoId", new { videoId });
        string? persistedError = null;
        await AnalysisDriver.WaitForAsync(async () =>
        {
            persistedError = await Seed.QueryAsync<string?>(factory, """
                SELECT e."Message"
                FROM app.video v LEFT JOIN wfc."ExecutionError" e ON e."WorkflowId" = v.intake_workflow_id
                WHERE v.id = @videoId
                ORDER BY e."PersistenceId"
                LIMIT 1
                """, new { videoId });
            return persistedError is not null;
        });
        var expected = $"Media source {operation} presign failed and will be retried: InvalidOperationException";
        Assert.Equal(expected, persistedError);
        Assert.Contains(logs.Entries, entry => entry.Contains("WorkflowCore.Services.WorkflowExecutor", StringComparison.Ordinal)
            && entry.Contains(expected, StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, entry => entry.Contains(key, StringComparison.Ordinal)
            || entry.Contains("Untrusted presign inner diagnostic", StringComparison.Ordinal));
        using var pending = await client.GetAsync($"/videos/{videoId}");
        Assert.Equal("pending", (await ManagementSession.JsonAsync(pending)).GetProperty("inspectionState").GetString());

        failure.Restore();
        Assert.Equal("accepted", (await WaitForInspectionAsync(client, videoId)).GetProperty("inspectionState").GetString());
        using var playback = await client.GetAsync($"/videos/{videoId}/playback");
        Assert.Equal(HttpStatusCode.OK, playback.StatusCode);
    }

    [Fact]
    public async Task Rendition_storage_failure_keeps_private_diagnostics_out_of_workflow_retry()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var provisioned = await CreateAsync();
        var failure = new StorageRequestFailure(request => request.Method == HttpMethod.Put
            && request.RequestUri?.AbsolutePath.EndsWith("/playback.mp4", StringComparison.Ordinal) == true,
            HttpStatusCode.Forbidden, "AccessDenied", includeObjectPath: true);
        using var logs = DiagnosticLogs.Create();
        await using var factory = new PlatformFactory(provisioned.Dependencies, configureServices: services =>
        {
            services.AddSingleton<HttpClientFactory>(failure);
            DiagnosticLogs.Capture(services, logs);
        });
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var session = client;
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");
        failure.FailRequests();
        using var completed = await client.UploadVideoAsync(matchId, "rendition-retry.mkv", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var key = MediaIntakeWorkflow.PlaybackKey(videoId);

        await AnalysisDriver.WaitForAsync(async () =>
        {
            var instanceId = await Seed.QueryAsync<string?>(factory,
                "SELECT intake_workflow_id FROM app.video WHERE id = @videoId", new { videoId });
            if (instanceId is null)
            {
                return false;
            }

            var instance = await factory.Services.GetRequiredService<IPersistenceProvider>().GetWorkflowInstance(instanceId, ct);
            return instance.ExecutionPointers.Any(pointer => pointer.RetryCount > 0);
        });
        Assert.Equal("pending", await Seed.QueryAsync<string>(factory,
            "SELECT inspection_state FROM app.video WHERE id = @videoId", new { videoId }));
        Assert.Null(await factory.Services.GetRequiredService<ObjectStore>().GetInfoAsync(key, ct));
        Assert.Contains(logs.Entries, entry => entry.Contains("Playback rendition storage failed", StringComparison.Ordinal)
            && entry.Contains("HTTP 403", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, entry => entry.Contains(key, StringComparison.Ordinal)
            || entry.Contains("private storage diagnostic", StringComparison.Ordinal));

        failure.RestoreRequests();
        Assert.Equal("accepted", (await WaitForInspectionAsync(client, videoId)).GetProperty("inspectionState").GetString());
        using var playback = await client.GetAsync($"/videos/{videoId}/playback");
        Assert.Equal(HttpStatusCode.OK, playback.StatusCode);
    }

    [Theory]
    [InlineData("put")]
    [InlineData("initiate")]
    [InlineData("complete")]
    public async Task Unconfirmed_rendition_write_releases_locks_and_can_be_retried(string stage)
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new Dictionary<string, string?>
        {
            ["Herberger:Workflows:Enabled"] = "false",
            ["Herberger:Uploads:CleanupEnabled"] = "false",
        };
        await using var original = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), settings);
        var fault = new StorageRequestPause(request =>
        {
            var uri = request.RequestUri;
            if (uri?.AbsolutePath.EndsWith("/playback.mp4", StringComparison.Ordinal) != true)
            {
                return false;
            }

            return stage switch
            {
                "put" => request.Method == HttpMethod.Put && !uri.Query.Contains("partNumber=", StringComparison.Ordinal),
                "initiate" => request.Method == HttpMethod.Post && uri.Query.Contains("uploads", StringComparison.Ordinal),
                "complete" => request.Method == HttpMethod.Post && uri.Query.Contains("uploadId=", StringComparison.Ordinal),
                _ => throw new InvalidOperationException($"Unknown rendition write stage: {stage}"),
            };
        }, afterResponse: true);
        await using var factory = new PlatformFactory(original.Dependencies, settings, services => services.AddSingleton<HttpClientFactory>(fault));
        var (coach, matchId) = await UploadSessionTests.CoachAndMatchAsync(factory);
        var videoId = await MediaSeed.PendingVideoAsync(factory, matchId, coach.Id);
        var key = MediaIntakeWorkflow.PlaybackKey(videoId);
        var step = ActivatorUtilities.CreateInstance<FinishIntakeStep>(factory.Services);
        step.Data = new MediaIntakeData { VideoId = videoId };
        var length = stage == "put" ? 32 : 64L * 1024 * 1024 + 1;
        var prefix = "playback"u8.ToArray();
        var store = factory.Services.GetRequiredService<ObjectStore>();
        using var s3 = new AmazonS3Client(new BasicAWSCredentials(RustFsFixture.AccessKey, RustFsFixture.SecretKey),
            new AmazonS3Config { ServiceURL = original.Dependencies.ObjectStoreEndpoint.ToString(), ForcePathStyle = true, AuthenticationRegion = "us-east-1" });

        await using var first = await PreparedAsync();
        fault.Arm();
        var write = step.StorePlaybackAsync(first, ct);
        await fault.Paused.WaitAsync(TimeSpan.FromSeconds(30), ct);
        factory.Time.Advance(TimeSpan.FromMinutes(2));
        await Assert.ThrowsAsync<TimeoutException>(() => write.WaitAsync(TimeSpan.FromSeconds(15), ct));
        Assert.Equal("pending", await Seed.QueryAsync<string>(factory, "SELECT inspection_state FROM app.video WHERE id = @videoId", new { videoId }));
        Assert.Null(await Seed.QueryAsync<string?>(factory, "SELECT playback_key FROM app.video WHERE id = @videoId", new { videoId }));

        var committed = await store.GetInfoAsync(key, ct);
        if (stage == "initiate")
        {
            Assert.Null(committed);
            Assert.Single(await UploadsAsync());
        }
        else
        {
            Assert.Equal(length, committed?.SizeBytes);
        }

        factory.Time.Advance(FinishIntakeStep.MultipartCleanupDelay);
        var cleanup = factory.Services.GetRequiredService<AbandonedUploadCleanup>();
        await cleanup.RunOnceAsync(ct);
        Assert.Empty(await UploadsAsync());
        Assert.Equal(committed, await store.GetInfoAsync(key, ct));

        await using var retry = await PreparedAsync();
        await step.StorePlaybackAsync(retry, ct).WaitAsync(TimeSpan.FromSeconds(30), ct);
        factory.Time.Advance(FinishIntakeStep.MultipartCleanupDelay);
        await cleanup.RunOnceAsync(ct);
        Assert.Empty(await UploadsAsync());
        Assert.Equal("accepted", await Seed.QueryAsync<string>(factory, "SELECT inspection_state FROM app.video WHERE id = @videoId", new { videoId }));
        Assert.Equal(length, (await store.GetInfoAsync(key, ct))?.SizeBytes);
        var read = new byte[prefix.Length];
        Assert.Equal(read.Length, await store.ReadPrefixAsync(key, read, ct));
        Assert.Equal(prefix, read);

        async Task<FileStream> PreparedAsync()
        {
            var file = File.Create(Path.GetTempFileName(), 4096, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            file.SetLength(length);
            await file.WriteAsync(prefix, ct);
            return file;
        }

        async Task<List<MultipartUpload>> UploadsAsync()
        {
            var page = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = store.Bucket, Prefix = key }, ct);
            return page.MultipartUploads ?? [];
        }
    }

    [Fact]
    public async Task Stranded_rendition_uploads_are_reconciled_after_abort_failure_and_restart()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = new Dictionary<string, string?>
        {
            ["Herberger:Workflows:Enabled"] = "false",
            ["Herberger:Uploads:CleanupEnabled"] = "false",
        };
        await using var original = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), settings);
        var dependencies = original.Dependencies;
        var failStorage = 1;
        var failedAborts = 0;
        using var logs = DiagnosticLogs.Create();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddHttpForwarder();
        await using var proxy = builder.Build();
        using var transport = new HttpMessageInvoker(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var forwarder = proxy.Services.GetRequiredService<IHttpForwarder>();
        var destination = dependencies.ObjectStoreEndpoint.GetLeftPart(UriPartial.Authority);
        proxy.Run(async context =>
        {
            var request = context.Request;
            if (Volatile.Read(ref failStorage) == 1 && request.Path.Value?.EndsWith("/playback.mp4", StringComparison.Ordinal) == true)
            {
                if (HttpMethods.IsPut(request.Method) && request.Query.ContainsKey("partNumber"))
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                if (HttpMethods.IsDelete(request.Method) && request.Query.ContainsKey("uploadId"))
                {
                    Interlocked.Increment(ref failedAborts);
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    context.Response.ContentType = "application/xml";
                    await context.Response.WriteAsync(
                        $"<Error><Code>AccessDenied</Code><Message>private storage diagnostic: {request.Path}</Message></Error>",
                        context.RequestAborted);
                    return;
                }
            }

            await forwarder.SendAsync(context, destination, transport, ForwarderRequestConfig.Empty, new PreserveHostTransformer());
        });
        await proxy.StartAsync(ct);

        var viaProxy = dependencies with { ObjectStoreEndpoint = new Uri(Assert.Single(proxy.Urls)) };
        using var s3 = new AmazonS3Client(new BasicAWSCredentials(RustFsFixture.AccessKey, RustFsFixture.SecretKey),
            new AmazonS3Config { ServiceURL = destination, ForcePathStyle = true, AuthenticationRegion = "us-east-1" });
        Guid videoId;
        string key;
        SeededMember coach;
        var playback = "committed playback"u8.ToArray();
        await using (var before = new PlatformFactory(viaProxy, settings, services => DiagnosticLogs.Capture(services, logs)))
        {
            Guid matchId;
            (coach, matchId) = await UploadSessionTests.CoachAndMatchAsync(before);
            videoId = await MediaSeed.PendingVideoAsync(before, matchId, coach.Id);
            key = MediaIntakeWorkflow.PlaybackKey(videoId);
            var step = ActivatorUtilities.CreateInstance<FinishIntakeStep>(before.Services);
            step.Data = new MediaIntakeData { VideoId = videoId };
            await using var sparse = File.Create(Path.GetTempFileName(), 4096, FileOptions.DeleteOnClose);
            sparse.SetLength(64L * 1024 * 1024 + 1);

            var failure = await Assert.ThrowsAsync<IOException>(() => step.StorePlaybackAsync(sparse, ct));
            Assert.Contains("HTTP 400", failure.Message, StringComparison.Ordinal);
            Assert.Contains("HTTP 403", failure.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(key, failure.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("private storage diagnostic", failure.ToString(), StringComparison.Ordinal);
            Assert.True(Volatile.Read(ref failedAborts) > 0);
            Assert.Single(await UploadsAsync(key));
            Assert.Equal("pending", await Seed.QueryAsync<string>(before, "SELECT inspection_state FROM app.video WHERE id = @videoId", new { videoId }));

            before.Time.Advance(FinishIntakeStep.MultipartCleanupDelay);
            var attempts = Volatile.Read(ref failedAborts);
            await before.Services.GetRequiredService<AbandonedUploadCleanup>().RunOnceAsync(ct);
            Assert.Contains(logs.Entries, entry => entry.Contains("Cleanup for an uncommitted upload creation failed", StringComparison.Ordinal)
                && entry.Contains("HTTP 403", StringComparison.Ordinal));
            Assert.DoesNotContain(logs.Entries, entry => entry.Contains(key, StringComparison.Ordinal)
                || entry.Contains("private storage diagnostic", StringComparison.Ordinal));
            Assert.True(Volatile.Read(ref failedAborts) > attempts);
            Assert.Single(await UploadsAsync(key));
            Assert.True(await Seed.QueryAsync<bool>(before,
                "SELECT cleanup_due_at > @now FROM app.upload_creation WHERE target_key = @key", new { key, now = before.Time.GetUtcNow() }));

            Volatile.Write(ref failStorage, 0);
            using var prepared = new MemoryStream(playback);
            await step.StorePlaybackAsync(prepared, ct);
            for (var i = 0; i < 20; i++)
            {
                await before.Services.GetRequiredService<ObjectStore>().CreateMultipartUploadAsync(key, "video/mp4", ct);
            }
        }

        await using var after = new PlatformFactory(dependencies, settings);
        after.Time.Advance(FinishIntakeStep.MultipartCleanupDelay + TimeSpan.FromSeconds(30));
        Assert.Equal(21, (await UploadsAsync(key)).Count);
        var worker = after.Services.GetRequiredService<AbandonedUploadCleanup>();
        await worker.RunOnceAsync(ct);
        Assert.Single(await UploadsAsync(key));
        after.Time.Advance(TimeSpan.FromSeconds(30));
        await worker.RunOnceAsync(ct);
        Assert.Empty(await UploadsAsync(key));
        Assert.False(await Seed.QueryAsync<bool>(after, "SELECT EXISTS (SELECT 1 FROM app.upload_creation WHERE target_key = @key)", new { key }));
        using var client = await ClientSession.SignInAsync(after, coach);
        using var response = await client.GetAsync($"/videos/{videoId}/playback");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(playback, await response.Content.ReadAsByteArrayAsync(ct));

        async Task<List<MultipartUpload>> UploadsAsync(string target)
        {
            var page = await s3.ListMultipartUploadsAsync(
                new ListMultipartUploadsRequest { BucketName = dependencies.Bucket, Prefix = target }, ct);
            return page.MultipartUploads ?? [];
        }
    }

    [Fact]
    public async Task No_more_than_two_ffmpeg_processes_run_at_once()
    {
        using var supervisor = new FfmpegSupervisor(Options.Create(new MediaLimits { MaxConcurrentProcesses = 6 }), NullLogger<FfmpegSupervisor>.Instance);
        string[] arguments = ["-hide_banner", "-f", "lavfi", "-i", "testsrc=size=640x480:rate=25", "-t", "3", "-f", "null", "-"];

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => supervisor.RunAsync(FfmpegSupervisor.Ffmpeg, arguments, TestContext.Current.CancellationToken)));

        Assert.All(outcomes, o => Assert.True(o.Succeeded, o.StandardError));
        Assert.Equal(2, supervisor.MaxObservedConcurrency);
    }

    [Fact]
    public async Task Concurrent_intakes_share_the_two_process_limit()
    {
        await using var factory = await CreateAsync();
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

    private Task<PlatformFactory> CreateAsync() => PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());

    private sealed class IncompleteProbe(FfmpegSupervisor supervisor) : IMediaProcessRunner
    {
        public Task<ProcessOutcome> RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken, string? sourceUrl = null) =>
            tool == FfmpegSupervisor.Ffprobe
                ? Task.FromResult(new ProcessOutcome(0, """
                    {
                      "streams": [{ "codec_type": "video", "codec_name": "h264", "width": 320, "height": 240 }],
                      "format": { "format_name": "mp4", "duration": "N/A" }
                    }
                    """, string.Empty, TimedOut: false))
                : supervisor.RunAsync(tool, arguments, cancellationToken, sourceUrl);
    }

    private sealed class TimingOutProcess(FfmpegSupervisor supervisor, string target, Func<bool> timedOut) : IMediaProcessRunner
    {
        public Task<ProcessOutcome> RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken, string? sourceUrl = null) =>
            tool == target && timedOut()
                ? Task.FromResult(new ProcessOutcome(1, string.Empty, string.Empty, TimedOut: true))
                : supervisor.RunAsync(tool, arguments, cancellationToken, sourceUrl);
    }

    private sealed class NoisyProcessFailure(FfmpegSupervisor supervisor, string target, Func<string?> failure) : IMediaProcessRunner
    {
        public Task<ProcessOutcome> RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken, string? sourceUrl = null) =>
            tool == target && failure() is { } stderr
                ? supervisor.RunAsync("sh", ["-c", "printf '%s\\n%s' \"$1\" \"$2\" >&2; exit 1", "test",
                    new string('x', FfmpegSupervisor.MaxCapturedErrorLength + 512), stderr], cancellationToken)
                : supervisor.RunAsync(tool, arguments, cancellationToken, sourceUrl);
    }

    private sealed class StalledRangeTransformer : PreserveHostTransformer
    {
        private int _stall = 1;

        public TaskCompletionSource HeadersSent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Disconnected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<bool> TransformResponseAsync(
            HttpContext httpContext, HttpResponseMessage? proxyResponse, CancellationToken cancellationToken)
        {
            var copyBody = await base.TransformResponseAsync(httpContext, proxyResponse, cancellationToken);
            if (proxyResponse?.StatusCode == HttpStatusCode.PartialContent
                && httpContext.Request.Headers.ContainsKey("Authorization")
                && Interlocked.Exchange(ref _stall, 0) == 1)
            {
                httpContext.Response.StatusCode = StatusCodes.Status206PartialContent;
                await httpContext.Response.StartAsync(cancellationToken);
                HeadersSent.SetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, httpContext.RequestAborted);
                }
                finally
                {
                    Disconnected.TrySetResult();
                }
            }

            return copyBody;
        }
    }

    private class PreserveHostTransformer : HttpTransformer
    {
        public override async ValueTask TransformRequestAsync(HttpContext httpContext, HttpRequestMessage proxyRequest,
            string destinationPrefix, CancellationToken cancellationToken)
        {
            await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);
            proxyRequest.Headers.Host = httpContext.Request.Host.Value;
        }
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
    private static Task<byte[]> GenerateClipAsync(string extension, params string[] codec) =>
        GenerateMediaAsync(extension, ["-f", "lavfi", "-i", "testsrc=size=320x240:rate=25"], ["-t", "2", .. codec]);

    private static async Task<byte[]> GenerateMediaAsync(string extension, string[] inputs, string[] outputOptions)
    {
        var path = Path.Combine(Path.GetTempPath(), $"herberger-{Guid.NewGuid():N}.{extension}");
        try
        {
            var start = new ProcessStartInfo(FfmpegSupervisor.Ffmpeg)
            {
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var argument in inputs.Prepend("-hide_banner").Concat(outputOptions).Append(path))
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

    private static void RemoveFileType(byte[] clip)
    {
        Assert.True(clip.AsSpan(4, 4).SequenceEqual("ftyp"u8));
        // Replace the atom without shifting existing chunk offsets.
        "free"u8.CopyTo(clip.AsSpan(4, 4));
    }

    private static void MoveMp4CoverBeforeTrack(byte[] clip)
    {
        // FFprobe encounters the cover when it reads udta, so move that box ahead of trak inside moov.
        var (movie, movieLength) = FindBox(clip, "moov"u8);
        var children = clip.AsSpan(movie + 8, movieLength - 8);
        var (track, _) = FindBox(children, "trak"u8);
        var (metadata, length) = FindBox(children, "udta"u8);
        Assert.True(track < metadata);
        var cover = children.Slice(metadata, length).ToArray();
        children[track..metadata].CopyTo(children[(track + length)..]);
        cover.CopyTo(children[track..]);

        static (int Offset, int Length) FindBox(ReadOnlySpan<byte> boxes, ReadOnlySpan<byte> type)
        {
            for (var offset = 0; offset + 8 <= boxes.Length;)
            {
                var length = BinaryPrimitives.ReadInt32BigEndian(boxes[offset..]);
                Assert.InRange(length, 8, boxes.Length - offset);
                if (boxes.Slice(offset + 4, 4).SequenceEqual(type))
                {
                    return (offset, length);
                }

                offset += length;
            }

            throw new InvalidOperationException($"Missing MP4 box {Encoding.ASCII.GetString(type)}.");
        }
    }
}
