using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.IntegrationTests.Processing;
using Herberger.Platform.Processing.Media;
using Herberger.Platform.Processing.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WorkflowCore.Interface;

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
    public async Task Committed_upload_resumes_intake_once_after_restart_and_completion_retry()
    {
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");
        PlatformDependencies dependencies;
        SeededMember coach;
        Guid videoId;
        string completePath;
        await using (var before = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" }))
        {
            dependencies = before.Dependencies;
            (coach, var matchId) = await UploadSessionTests.CoachAndMatchAsync(before);
            using var client = await ClientSession.SignInAsync(before, coach);
            var uploads = $"/matches/{matchId}/videos/uploads";
            using var created = await client.SendAsync(HttpMethod.Post, uploads,
                new { fileName = "game.mkv", sizeBytes = clip.LongLength, contentType = "video/x-matroska" });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutPartAsync(matchId, uploadId, 1, clip)).StatusCode);
            completePath = $"{uploads}/{uploadId}/complete";
            using var completed = await client.SendAsync(HttpMethod.Post, completePath);
            Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
            videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
            Assert.Equal(0L, await CountIntakesAsync(before, videoId));
        }

        await using var after = new PlatformFactory(dependencies);
        using var retry = await ClientSession.SignInAsync(after, coach);
        using var replay = await retry.SendAsync(HttpMethod.Post, completePath);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(videoId, (await ManagementSession.JsonAsync(replay)).GetProperty("videoId").GetGuid());
        Assert.Equal("accepted", (await WaitForInspectionAsync(retry, videoId)).GetProperty("inspectionState").GetString());
        Assert.Equal(1L, await CountIntakesAsync(after, videoId));
    }

    private static Task<long> CountIntakesAsync(PlatformFactory factory, Guid videoId) =>
        Seed.QueryAsync<long>(factory, """SELECT count(*) FROM wfc."Workflow" WHERE "Reference" = @reference""",
            new { reference = videoId.ToString("N") });

    [Fact]
    public async Task An_older_intake_that_cannot_start_does_not_block_later_videos()
    {
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");
        PlatformDependencies dependencies;
        SeededMember coach;
        Guid older;
        Guid later;
        await using (var before = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Workflows:Enabled"] = "false" }))
        {
            dependencies = before.Dependencies;
            (coach, var matchId) = await UploadSessionTests.CoachAndMatchAsync(before);
            using var client = await ClientSession.SignInAsync(before, coach);
            older = await UploadAsync("older.mkv");
            before.Time.Advance(TimeSpan.FromSeconds(1));
            later = await UploadAsync("later.mkv");
            await Seed.ExecuteAsync(before, """
                CREATE TABLE app.test_intake_failure (reference text PRIMARY KEY);
                CREATE FUNCTION app.fail_test_intake() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM app.test_intake_failure WHERE reference = NEW."Reference") THEN
                        RAISE EXCEPTION 'Injected media intake scheduling failure';
                    END IF;
                    RETURN NEW;
                END;
                $$;
                CREATE TRIGGER fail_test_intake BEFORE INSERT ON wfc."Workflow" FOR EACH ROW
                EXECUTE FUNCTION app.fail_test_intake();
                INSERT INTO app.test_intake_failure (reference) VALUES (@reference);
                """, new { reference = older.ToString("N") });

            async Task<Guid> UploadAsync(string fileName)
            {
                using var response = await client.UploadVideoAsync(matchId, fileName, clip);
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                return (await ManagementSession.JsonAsync(response)).GetProperty("videoId").GetGuid();
            }
        }

        await using var recovered = new PlatformFactory(dependencies);
        using var resumed = await ClientSession.SignInAsync(recovered, coach);
        Assert.Equal("accepted", (await WaitForInspectionAsync(resumed, later)).GetProperty("inspectionState").GetString());
        Assert.Equal(0L, await CountIntakesAsync(recovered, older));
        Assert.True(await Seed.QueryAsync<bool>(recovered, "SELECT intake_start_order > 0 FROM app.video WHERE id = @older", new { older }));
        await Seed.ExecuteAsync(recovered, "DELETE FROM app.test_intake_failure;");
        Assert.Equal("accepted", (await WaitForInspectionAsync(resumed, older)).GetProperty("inspectionState").GetString());
        Assert.Equal(1L, await CountIntakesAsync(recovered, older));
        Assert.Equal(1L, await CountIntakesAsync(recovered, later));
    }

    [Fact]
    public async Task Store_loss_after_upload_keeps_intake_pending_until_the_source_recovers()
    {
        var ct = TestContext.Current.CancellationToken;
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");
        await using var relay = new TcpRelay(objectStore.Endpoint);
        PlatformDependencies dependencies;
        SeededMember coach;
        Guid videoId;
        await using (var before = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?>
            {
                ["Herberger:Workflows:Enabled"] = "false",
                ["Herberger:ObjectStore:Endpoint"] = relay.Endpoint.ToString(),
            }))
        {
            dependencies = before.Dependencies;
            (coach, var matchId) = await UploadSessionTests.CoachAndMatchAsync(before);
            using var client = await ClientSession.SignInAsync(before, coach);
            using var uploaded = await client.UploadVideoAsync(matchId, "game.mkv", clip);
            Assert.Equal(HttpStatusCode.Accepted, uploaded.StatusCode);
            videoId = (await ManagementSession.JsonAsync(uploaded)).GetProperty("videoId").GetGuid();
            await relay.StopAsync();

            var host = before.Services.GetRequiredService<IWorkflowHost>();
            await host.StartAsync(ct);
            try
            {
                await before.Services.GetRequiredService<MediaIntake>().SchedulePendingAsync(ct);
                var instanceId = await Seed.QueryAsync<string>(before,
                    """SELECT "InstanceId"::text FROM wfc."Workflow" WHERE "Reference" = @reference""", new { reference = videoId.ToString("N") });
                var persistence = before.Services.GetRequiredService<IPersistenceProvider>();
                await AnalysisDriver.WaitForAsync(async () =>
                    (await persistence.GetWorkflowInstance(instanceId, ct)).ExecutionPointers
                        .Any(pointer => pointer.SleepUntil > DateTime.UtcNow));
                Assert.Equal("pending", await Seed.QueryAsync<string>(before,
                    "SELECT inspection_state FROM app.video WHERE id = @videoId", new { videoId }));
            }
            finally
            {
                await host.StopAsync(CancellationToken.None);
            }
        }

        await using var recovered = new PlatformFactory(dependencies);
        using var resumed = await ClientSession.SignInAsync(recovered, coach);
        Assert.Equal("accepted", (await WaitForInspectionAsync(resumed, videoId)).GetProperty("inspectionState").GetString());
        Assert.Equal(1L, await CountIntakesAsync(recovered, videoId));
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
        Assert.Equal(clip.LongLength, video.GetProperty("sizeBytes").GetInt64());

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
    public async Task Playback_contains_the_inspected_motion_video_when_cover_art_is_first()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await CreateAsync();
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var supervisor = factory.Services.GetRequiredService<FfmpegSupervisor>();
        var directory = Directory.CreateTempSubdirectory("herberger-cover-");
        var coverPath = Path.Combine(directory.FullName, "cover.jpg");
        var sourcePath = Path.Combine(directory.FullName, "source.mp4");
        var playbackPath = Path.Combine(directory.FullName, "playback.mp4");
        try
        {
            var artwork = await supervisor.RunAsync(FfmpegSupervisor.Ffmpeg,
                ["-f", "lavfi", "-i", "color=red:s=64x64", "-frames:v", "1", coverPath], ct);
            Assert.True(artwork.Succeeded, artwork.StandardError);
            var source = await supervisor.RunAsync(FfmpegSupervisor.Ffmpeg,
                ["-i", coverPath, "-f", "lavfi", "-i", "testsrc=size=320x240:rate=25", "-t", "2",
                 "-map", "0:v", "-map", "1:v", "-c:v:0", "copy", "-disposition:v:0", "attached_pic",
                 "-c:v:1", "libx264", "-pix_fmt:v:1", "yuv420p", sourcePath], ct);
            Assert.True(source.Succeeded, source.StandardError);
            var clip = CoverFirst(await File.ReadAllBytesAsync(sourcePath, ct));
            await File.WriteAllBytesAsync(sourcePath, clip, ct);
            var order = await supervisor.RunAsync(FfmpegSupervisor.Ffprobe,
                ["-v", "error", "-show_entries", "stream=index:stream_disposition=attached_pic", "-of", "json", sourcePath], ct);
            Assert.True(order.Succeeded, order.StandardError);
            using var sourceInfo = JsonDocument.Parse(order.StandardOutput);
            Assert.Equal(1, sourceInfo.RootElement.GetProperty("streams")[0].GetProperty("disposition").GetProperty("attached_pic").GetInt32());

            using var completed = await client.UploadVideoAsync(matchId, "game.mp4", clip, "video/mp4");
            Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
            var videoId = (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid();
            Assert.Equal("accepted", (await WaitForInspectionAsync(client, videoId)).GetProperty("inspectionState").GetString());

            using var playback = await client.GetAsync($"/videos/{videoId}/playback");
            Assert.Equal(HttpStatusCode.OK, playback.StatusCode);
            await File.WriteAllBytesAsync(playbackPath, await playback.Content.ReadAsByteArrayAsync(ct), ct);
            var probe = await supervisor.RunAsync(FfmpegSupervisor.Ffprobe,
                ["-v", "error", "-count_frames", "-select_streams", "v", "-show_entries", "stream=codec_name,width,height,nb_read_frames",
                 "-of", "json", playbackPath], ct);
            Assert.True(probe.Succeeded, probe.StandardError);
            using var playbackInfo = JsonDocument.Parse(probe.StandardOutput);
            var motion = Assert.Single(playbackInfo.RootElement.GetProperty("streams").EnumerateArray());
            Assert.Equal("h264", motion.GetProperty("codec_name").GetString());
            Assert.Equal(320, motion.GetProperty("width").GetInt32());
            Assert.Equal(240, motion.GetProperty("height").GetInt32());
            Assert.Equal("50", motion.GetProperty("nb_read_frames").GetString());
        }
        finally
        {
            File.Delete(coverPath);
            File.Delete(sourcePath);
            File.Delete(playbackPath);
            directory.Delete();
        }
    }

    // FFmpeg writes MP4 cover metadata after the tracks. Moving it before them makes ffprobe enumerate the cover first
    // without changing media data or chunk offsets.
    private static byte[] CoverFirst(byte[] clip)
    {
        var moov = FindBox(clip, "moov"u8);
        var contents = clip.AsSpan(moov + 8, BinaryPrimitives.ReadInt32BigEndian(clip.AsSpan(moov)) - 8);
        var cover = FindBox(contents, "udta"u8);
        var coverSize = BinaryPrimitives.ReadInt32BigEndian(contents[cover..]);
        var reordered = (byte[])clip.Clone();
        contents.Slice(cover, coverSize).CopyTo(reordered.AsSpan(moov + 8));
        contents[..cover].CopyTo(reordered.AsSpan(moov + 8 + coverSize));
        return reordered;
    }

    private static int FindBox(ReadOnlySpan<byte> boxes, ReadOnlySpan<byte> type)
    {
        for (var start = 0; start <= boxes.Length - 8;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(boxes[start..]);
            Assert.InRange(length, 8, boxes.Length - start);
            if (boxes.Slice(start + 4, 4).SequenceEqual(type))
            {
                return start;
            }

            start += length;
        }

        throw new InvalidDataException($"Missing MP4 box {Encoding.ASCII.GetString(type)}.");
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
    public async Task A_clip_above_the_resolution_limit_is_rejected_with_a_next_step()
    {
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, SmtpCaptureServer.UnreachablePort(), new Dictionary<string, string?> { ["Herberger:Media:MaxWidth"] = "160" });
        var (client, matchId) = await UploadSessionTests.CoachWithMatchAsync(factory);
        using var _ = client;
        var clip = await GenerateClipAsync("mkv", "-c:v", "libx264", "-pix_fmt", "yuv420p");

        using var completed = await client.UploadVideoAsync(matchId, "wide.mkv", clip);
        Assert.Equal(HttpStatusCode.Accepted, completed.StatusCode);
        var video = await WaitForInspectionAsync(client, (await ManagementSession.JsonAsync(completed)).GetProperty("videoId").GetGuid());

        Assert.Equal("rejected", video.GetProperty("inspectionState").GetString());
        Assert.Equal(320, video.GetProperty("width").GetInt32());
        var reason = video.GetProperty("rejectionReason").GetString();
        Assert.Contains("resolution is above", reason, StringComparison.Ordinal);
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
    public async Task No_more_than_two_ffmpeg_processes_run_at_once()
    {
        using var supervisor = new FfmpegSupervisor(Options.Create(new MediaLimits()), NullLogger<FfmpegSupervisor>.Instance);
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
    internal static async Task<byte[]> GenerateClipAsync(string extension, params string[] codec)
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
