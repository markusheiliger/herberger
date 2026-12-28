using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Domain.Processing;

namespace Herberger.Platform.ContractTests.Staff;

[Collection(StaffContractCollection.Name)]
public sealed class JobOutcomeContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Only_one_completed_upload_owned_by_this_attempt_can_be_published_once()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var (analysisId, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var otherVideo = await MediaSeed.AcceptedVideoAsync(factory, club.MatchId, club.Coach.Id, [2]);
        var (_, otherJobId) = await StaffSeed.JobAsync(factory, otherVideo.Id, club.Coach.Id);
        var registered = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registered.Secret);
        var (attemptId, credential) = await manager.ClaimAsync(jobId);
        var (_, otherCredential) = await manager.ClaimAsync(otherJobId);
        using var job = StaffSession.For(factory, credential);
        using var otherJob = StaffSession.For(factory, otherCredential);
        var upload = await job.UploadArtifactAsync("detection-results", [1]);
        var extra = await job.UploadArtifactAsync("detection-results", [2]);
        var foreign = await otherJob.UploadArtifactAsync("detection-results", [3]);
        var open = await job.SendAsync(
            HttpMethod.Post, "/job/artifacts/uploads", new { fileName = "open.json", sizeBytes = 1, contentType = "application/json", kind = "detection-results" });
        var openId = (await ManagementSession.JsonAsync(open)).GetProperty("uploadId").GetGuid();
        Assert.Equal(0L, await ArtifactCountAsync());

        string? detail = null;
        foreach (var ids in new[] { Array.Empty<Guid>(), [upload, extra], [upload, upload], [foreign], [openId], [Guid.NewGuid()] })
        {
            var rejected = await ReportAsync(ids);
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
            await ResponseSchemaValidator.Staff.AssertMatchesAsync(rejected);
            var problem = await ManagementSession.JsonAsync(rejected);
            var message = problem.GetProperty("detail").GetString();
            Assert.Contains("requires exactly one completed artifact upload for this attempt. Complete the upload, then report success using only its upload ID",
                message, StringComparison.Ordinal);
            detail ??= message;
            Assert.Equal(detail, message);
        }

        Assert.Equal(6L, await Seed.QueryAsync<long>(
            factory, "SELECT count(*) FROM app.access_denial WHERE caller_id = @attemptId AND operation = 'POST /api/staff/v1/job/outcome'", new { attemptId }));
        Assert.Equal(0L, await ArtifactCountAsync());
        var accepted = await ReportAsync([upload]);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        await ResponseSchemaValidator.Staff.AssertMatchesAsync(accepted);
        var repeated = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed" });
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal((await ManagementSession.JsonAsync(accepted)).GetRawText(), (await ManagementSession.JsonAsync(repeated)).GetRawText());
        Assert.Equal(1L, await ArtifactCountAsync());
        Assert.Equal(1L, await Seed.QueryAsync<long>(
            factory, """SELECT count(*) FROM wfc."Event" WHERE "EventName" = 'job-attempt-ended' AND "EventKey" = @key""",
            new { key = jobId.ToString("N") }));

        Task<HttpResponseMessage> ReportAsync(Guid[] ids) =>
            job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded", artifactUploadIds = ids });

        Task<long> ArtifactCountAsync() =>
            Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.artifact WHERE analysis_id = @analysisId", new { analysisId });
    }

    [Theory]
    [InlineData("progress")]
    [InlineData("outcome")]
    public async Task Claim_ending_after_authentication_is_audited_and_returns_recovery_guidance(string operation)
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registered = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registered.Secret);
        var (attemptId, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);
        // No row is updated if the claim ends after authorization but before the endpoint's conditional write.
        await Seed.ExecuteAsync(factory, """
            CREATE FUNCTION app.skip_attempt_write() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RETURN NULL;
            END;
            $$;
            CREATE TRIGGER skip_attempt_write BEFORE UPDATE ON app.job_attempt
                FOR EACH ROW EXECUTE FUNCTION app.skip_attempt_write();
            """);

        var reply = await job.SendAsync(HttpMethod.Post, $"/job/{operation}?test=not-audit-data",
            operation == "progress" ? (object)new { percent = 50 } : new { result = "failed" });

        Assert.Equal(HttpStatusCode.Unauthorized, reply.StatusCode);
        await ResponseSchemaValidator.Staff.AssertMatchesAsync(reply);
        Assert.Contains("attempt has ended. Stop work on this attempt and ask the Staff Manager for a new claim",
            (await ManagementSession.JsonAsync(reply)).GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(("job", attemptId, $"POST /api/staff/v1/job/{operation}", "expired"),
            await Seed.QueryAsync<(string, Guid, string, string)>(factory, "SELECT caller_kind, caller_id, operation, reason FROM app.access_denial"));
    }

    [Theory]
    [InlineData(false, JobAttempt.DefaultFailureReason)]
    [InlineData(true, JobAttempt.ResourceNeedsUnmetReason)]
    public async Task Progress_and_outcome_reject_free_text_and_the_platform_writes_failure_reasons(bool unmet, string reason)
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var club = await StaffSeed.ClubAsync(factory, [1]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registered = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        using var manager = StaffSession.For(factory, registered.Secret);
        var (attemptId, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);

        Assert.Equal(HttpStatusCode.BadRequest, (await job.SendAsync(HttpMethod.Post, "/job/progress", new { percent = 5, message = "private" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "failed", failureReason = "private" })).StatusCode);
        var report = await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = unmet ? "succeeded" : "failed", resourceNeedsUnmet = unmet });
        Assert.Equal(HttpStatusCode.OK, report.StatusCode);
        await ResponseSchemaValidator.Staff.AssertMatchesAsync(report);
        var outcome = await ManagementSession.JsonAsync(report);
        Assert.Equal("failed", outcome.GetProperty("result").GetString());
        Assert.Equal(reason, outcome.GetProperty("failureReason").GetString());
        Assert.Equal(reason, await Seed.QueryAsync<string>(
            factory, "SELECT failure_reason FROM app.job_attempt WHERE id = @attemptId", new { attemptId }));
    }
}
