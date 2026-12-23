using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;

namespace Herberger.Platform.ContractTests.Infrastructure;

/// <summary>An HTTPS client that calls the Staff API with a Manager secret or a job credential (contracts/staff-api.md).</summary>
public sealed class StaffSession : IDisposable
{
    public const string Prefix = "/api/staff/v1";

    private StaffSession(HttpClient client) => Client = client;

    public HttpClient Client { get; }

    public static StaffSession For(PlatformFactory factory, string secret)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var client = factory.CreateDefaultClient(new Uri("https://localhost"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return new StaffSession(client);
    }

    public Task<HttpResponseMessage> GetAsync(string path) => Client.GetAsync(Prefix + path, TestContext.Current.CancellationToken);

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, Prefix + path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Claims a job and returns the attempt ID and job credential.</summary>
    public async Task<(Guid AttemptId, string Credential)> ClaimAsync(Guid jobId)
    {
        var response = await SendAsync(HttpMethod.Post, $"/manager/jobs/{jobId}/claims");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var claim = await ManagementSession.JsonAsync(response);
        return (claim.GetProperty("attemptId").GetGuid(), claim.GetProperty("jobCredential").GetString()!);
    }

    /// <summary>Uploads a one-part artifact and completes it; returns its upload ID.</summary>
    public async Task<Guid> UploadArtifactAsync(string kind, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var created = await SendAsync(
            HttpMethod.Post, "/job/artifacts/uploads", new { fileName = "result.bin", sizeBytes = content.LongLength, contentType = kind == "detection-results" ? "application/json" : "video/mp4", kind });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        await ResponseSchemaValidator.Staff.AssertMatchesAsync(created);
        var creation = await ManagementSession.JsonAsync(created);
        var uploadId = creation.GetProperty("uploadId").GetGuid();
        Assert.Equal(1, creation.GetProperty("partCount").GetInt32());
        var path = $"/job/artifacts/uploads/{uploadId}";
        Assert.Equal(Prefix + path, created.Headers.Location?.OriginalString);

        using var part = await PutPartAsync(uploadId, 1, content);
        Assert.Equal(HttpStatusCode.NoContent, part.StatusCode);
        await ResponseSchemaValidator.Staff.AssertMatchesAsync(part);

        using var completed = await SendAsync(HttpMethod.Post, path + "/complete");
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        await ResponseSchemaValidator.Staff.AssertMatchesAsync(completed);
        var progress = await ManagementSession.JsonAsync(completed);
        Assert.Equal(uploadId, progress.GetProperty("uploadId").GetGuid());
        Assert.Equal("completed", progress.GetProperty("status").GetString());
        Assert.Equal(1, Assert.Single(progress.GetProperty("receivedParts").EnumerateArray()).GetInt32());
        return uploadId;
    }

    public Task<HttpResponseMessage> PutPartAsync(Guid uploadId, int partNumber, byte[] content)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"{Prefix}/job/artifacts/uploads/{uploadId}/parts/{partNumber}")
        {
            Content = new ByteArrayContent(content),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public void Dispose() => Client.Dispose();
}

/// <summary>Seeds Staff Manager registrations, analyses and jobs directly in the database.</summary>
public static class StaffSeed
{
    /// <summary>An active registration; returns its ID and secret.</summary>
    public static async Task<(Guid Id, string Secret, string ContactEmail)> ManagerAsync(PlatformFactory factory, Guid registeredBy, string displayName = "Garage rig")
    {
        var id = Guid.NewGuid();
        var secret = "hm_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var contactEmail = $"rig.{id:N}@example.net";
        await Seed.ExecuteAsync(
            factory,
            """
            INSERT INTO app.staff_manager (id, display_name, contact_email, secret_hash, status, registered_by, registered_at)
            VALUES (@id, @displayName, @contactEmail, @hash, 'active', @registeredBy, @now)
            """,
            new { id, displayName, contactEmail, hash = SHA256.HashData(Encoding.UTF8.GetBytes(secret)), registeredBy, now = PlatformFactory.Start });
        return (id, secret, contactEmail);
    }

    /// <summary>A waiting analysis of the video with one available job.</summary>
    public static async Task<(Guid AnalysisId, Guid JobId)> JobAsync(
        PlatformFactory factory, Guid videoId, Guid requestedBy, string kind = "detection", decimal cpuCores = 2, int memoryMib = 4096, bool requiresGpu = false,
        TimeSpan createdAfterStart = default)
    {
        var analysisId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        await Seed.ExecuteAsync(
            factory,
            """
            INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at)
            VALUES (@analysisId, @videoId, @requestedBy, 'waiting', @now, @now);
            INSERT INTO app.job (id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu, state, created_at)
            VALUES (@jobId, @analysisId, @kind, @cpuCores, @memoryMib, @requiresGpu, 'available', @now);
            """,
            new { analysisId, jobId, videoId, requestedBy, kind, cpuCores, memoryMib, requiresGpu, now = PlatformFactory.Start + createdAfterStart });
        return (analysisId, jobId);
    }

    /// <summary>A completed analysis of the video with stored detection results and overlay.</summary>
    public static async Task<(Guid AnalysisId, Guid DetectionsId, Guid OverlayId)> CompletedAnalysisAsync(
        PlatformFactory factory, Guid videoId, Guid requestedBy, Guid administratorId, byte[] detections, byte[] overlay)
    {
        ArgumentNullException.ThrowIfNull(detections);
        ArgumentNullException.ThrowIfNull(overlay);
        var (analysisId, jobId) = await JobAsync(factory, videoId, requestedBy);
        var manager = await ManagerAsync(factory, administratorId);
        var attemptId = Guid.NewGuid();
        var detectionsId = Guid.NewGuid();
        var overlayId = Guid.NewGuid();
        var detectionsKey = $"artifacts/{detectionsId:N}";
        var overlayKey = $"artifacts/{overlayId:N}";
        var store = await MediaSeed.StoreAsync(factory);
        await store.PutAsync(detectionsKey, new MemoryStream(detections), "application/json", TestContext.Current.CancellationToken);
        await store.PutAsync(overlayKey, new MemoryStream(overlay), "video/mp4", TestContext.Current.CancellationToken);
        await Seed.ExecuteAsync(
            factory,
            """
            UPDATE app.analysis SET stage = 'completed' WHERE id = @analysisId;
            UPDATE app.job SET state = 'succeeded', attempt_count = 1 WHERE id = @jobId;
            INSERT INTO app.job_attempt (id, job_id, attempt_number, manager_id, credential_hash, claimed_at, ended_at, result)
            VALUES (@attemptId, @jobId, 1, @managerId, @hash, @now, @now, 'succeeded');
            INSERT INTO app.artifact (id, analysis_id, job_attempt_id, kind, object_key, content_type, size_bytes, created_at)
            VALUES (@detectionsId, @analysisId, @attemptId, 'detection-results', @detectionsKey, 'application/json', @detectionsSize, @now),
                   (@overlayId, @analysisId, @attemptId, 'overlay-video', @overlayKey, 'video/mp4', @overlaySize, @now);
            """,
            new
            {
                analysisId,
                jobId,
                attemptId,
                managerId = manager.Id,
                hash = Guid.NewGuid().ToByteArray(),
                detectionsId,
                overlayId,
                detectionsKey,
                overlayKey,
                detectionsSize = detections.LongLength,
                overlaySize = overlay.LongLength,
                now = PlatformFactory.Start,
            });
        return (analysisId, detectionsId, overlayId);
    }

    /// <summary>An administrator, a coached team and match, and an accepted video with <paramref name="playback"/> as content.</summary>
    public static async Task<(SeededMember Administrator, SeededMember Coach, Guid MatchId, Guid VideoId)> ClubAsync(PlatformFactory factory, byte[] playback)
    {
        var administrator = await Seed.MemberAsync(factory, "Ada Admin", true);
        var coach = await Seed.MemberAsync(factory, "Carl Coach", false);
        var teamId = await MediaSeed.TeamAsync(factory, "Under 12", coach.Id);
        var matchId = await MediaSeed.MatchAsync(factory, teamId, coach.Id, "Derby day");
        var video = await MediaSeed.AcceptedVideoAsync(factory, matchId, coach.Id, playback);
        return (administrator, coach, matchId, video.Id);
    }
}
