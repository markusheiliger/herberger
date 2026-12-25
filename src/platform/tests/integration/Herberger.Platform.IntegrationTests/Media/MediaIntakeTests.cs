using System.Diagnostics;
using System.Net;
using System.Text;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Processing;
using Herberger.Platform.Processing.Media;
using Herberger.Platform.Processing.Workflows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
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
    public async Task H264_in_mkv_is_accepted_with_a_fast_start_mp4_and_recorded_properties()
    {
        await using var factory = await CreateAsync();
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");

        var completed = await client.UploadVideoAsync(matchId, "game.mkv", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
        var video = await WaitForInspectionAsync(client, videoId);

        Assert.Equal("accepted", video.GetProperty("inspectionState").GetString());
        Assert.Equal("h264", video.GetProperty("videoCodec").GetString());
        Assert.Contains("matroska", video.GetProperty("container").GetString(), StringComparison.Ordinal);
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

    [Fact]
    public async Task An_interrupted_object_store_read_leaves_intake_pending_until_it_recovers()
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
                if (Interlocked.Increment(ref interrupted) == 1)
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
        await using var factory = new PlatformFactory(dependencies.Dependencies with { ObjectStoreEndpoint = new Uri(Assert.Single(proxy.Urls)) });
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

    private sealed class PreserveHostTransformer : HttpTransformer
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
