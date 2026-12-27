using System.Net;
using Dapper;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Microsoft.Extensions.DependencyInjection;

namespace Herberger.Platform.ContractTests.Staff;

[Collection(ContractDependenciesCollection.Name)]
public sealed class ArtifactUploadContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task An_oversized_artifact_gets_413_with_the_exact_limit_and_single_artifact_guidance()
    {
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Media:MaxSizeBytes"] = "1000" });
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        using var manager = StaffSession.For(factory, (await StaffSeed.ManagerAsync(factory, club.Administrator.Id)).Secret);
        var (_, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);

        using var tooLarge = await job.SendAsync(HttpMethod.Post, "/job/artifacts/uploads",
            new { fileName = "result.json", sizeBytes = 1001, contentType = "application/json", kind = "detection-results" });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        await ResponseSchemaValidator.Staff.AssertMatchesAsync(tooLarge);
        var problem = await ManagementSession.JsonAsync(tooLarge);
        Assert.Equal("https://herberger.app/problems/too-large", problem.GetProperty("type").GetString());
        var detail = problem.GetProperty("detail").GetString();
        Assert.Contains("limit of 1,000 bytes.", detail, StringComparison.Ordinal);
        Assert.Contains("Generate a smaller artifact of the same kind and upload it as a single file.", detail, StringComparison.Ordinal);
        Assert.DoesNotContain("split", detail, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Artifact_mutation_rechecks_claim_after_authentication(bool complete, bool replay)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(),
            new Dictionary<string, string?> { ["Herberger:Jobs:ExpirySweepEnabled"] = "false" });
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        using var manager = StaffSession.For(factory, (await StaffSeed.ManagerAsync(factory, club.Administrator.Id)).Secret);
        var (attemptId, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);
        using var created = await job.SendAsync(HttpMethod.Post, "/job/artifacts/uploads",
            new { fileName = "result.json", sizeBytes = 2, contentType = "application/json", kind = "detection-results" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var uploadId = (await ManagementSession.JsonAsync(created)).GetProperty("uploadId").GetGuid();
        if (complete)
        {
            using var part = await job.PutPartAsync(uploadId, 1, "{}"u8.ToArray());
            Assert.Equal(HttpStatusCode.NoContent, part.StatusCode);
        }

        var completePath = $"/job/artifacts/uploads/{uploadId}/complete";
        if (replay)
        {
            using var completed = await job.SendAsync(HttpMethod.Post, completePath);
            Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        }

        var locked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unblock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transaction = factory.Services.GetRequiredService<PlatformDatabase>().WriteAsync(async session =>
        {
            await new LockJobAttemptQuery(attemptId).ExecuteAsync(session, ct);
            locked.SetResult();
            await unblock.Task.WaitAsync(ct);
            if (complete)
            {
                await session.Connection.ExecuteAsync(new CommandDefinition(
                    "UPDATE app.job_attempt SET ended_at = @Now, result = 'failed' WHERE id = @attemptId",
                    new { Now = factory.Time.GetUtcNow(), attemptId }, session.Transaction, cancellationToken: ct));
            }
        }, ct);
        Task<HttpResponseMessage> response;
        try
        {
            await locked.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            response = complete
                ? job.SendAsync(HttpMethod.Post, completePath)
                : job.PutPartAsync(uploadId, 1, "{}"u8.ToArray());
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (!response.IsCompleted && !await Seed.QueryAsync<bool>(factory,
                """
                SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database()
                    AND wait_event_type = 'Lock' AND query LIKE '%SELECT 1 FROM app.job_attempt%')
                """))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
            }

            if (!complete)
            {
                factory.Time.Advance(TimeSpan.FromMinutes(5));
            }
        }
        finally
        {
            unblock.TrySetResult();
            await transaction;
        }

        using var denied = await response;
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        await ResponseSchemaValidator.Staff.AssertMatchesAsync(denied);
        var operation = complete ? "POST" : "PUT";
        Assert.Equal(1, await Seed.QueryAsync<int>(factory, """
            SELECT count(*)::int FROM app.access_denial
            WHERE caller_kind = 'job' AND caller_id = @attemptId AND starts_with(operation, @route)
              AND reason = 'unauthenticated'
            """, new { attemptId, route = $"{operation} {StaffSession.Prefix}/job/artifacts/uploads/{{uploadId:" }));
        Assert.Equal(replay ? "completed" : "open", await Seed.QueryAsync<string>(
            factory, "SELECT status FROM app.upload_session WHERE id = @uploadId", new { uploadId }));
        Assert.Equal(complete ? 1 : 0, await Seed.QueryAsync<int>(factory,
            "SELECT count(*) FROM app.upload_part WHERE upload_session_id = @uploadId", new { uploadId }));
    }

    [Fact]
    public async Task Artifact_upload_accepts_replacement_parts_completion_and_cancellation()
    {
        var ct = TestContext.Current.CancellationToken;
        var contract = ResponseSchemaValidator.Staff;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort());
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        using var manager = StaffSession.For(factory, (await StaffSeed.ManagerAsync(factory, club.Administrator.Id)).Secret);
        var (_, credential) = await manager.ClaimAsync(jobId);
        using var job = StaffSession.For(factory, credential);

        var uploaded = await StartAsync();
        foreach (var payload in new[] { "[]"u8.ToArray(), "{}"u8.ToArray() })
        {
            using var part = await job.PutPartAsync(uploaded, 1, payload);
            Assert.Equal(HttpStatusCode.NoContent, part.StatusCode);
            await contract.AssertMatchesAsync(part);
            Assert.Empty(await part.Content.ReadAsByteArrayAsync(ct));
        }

        var completePath = $"/job/artifacts/uploads/{uploaded}/complete";
        using var completed = await job.SendAsync(HttpMethod.Post, completePath);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        await contract.AssertMatchesAsync(completed);
        var progress = await ManagementSession.JsonAsync(completed);
        Assert.Equal(uploaded, progress.GetProperty("uploadId").GetGuid());
        Assert.Equal("completed", progress.GetProperty("status").GetString());
        Assert.Equal(1, Assert.Single(progress.GetProperty("receivedParts").EnumerateArray()).GetInt32());
        using var repeated = await job.SendAsync(HttpMethod.Post, completePath);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        await contract.AssertMatchesAsync(repeated);
        Assert.Equal(await completed.Content.ReadAsStringAsync(ct), await repeated.Content.ReadAsStringAsync(ct));

        var cancelled = await StartAsync();
        using var cancelledPart = await job.PutPartAsync(cancelled, 1, "{}"u8.ToArray());
        Assert.Equal(HttpStatusCode.NoContent, cancelledPart.StatusCode);
        var cancelPath = $"/job/artifacts/uploads/{cancelled}";
        using var cancellation = await job.SendAsync(HttpMethod.Delete, cancelPath);
        Assert.Equal(HttpStatusCode.NoContent, cancellation.StatusCode);
        await contract.AssertMatchesAsync(cancellation);
        Assert.Empty(await cancellation.Content.ReadAsByteArrayAsync(ct));
        using var afterCancel = await job.GetAsync(cancelPath);
        await contract.AssertMatchesAsync(afterCancel);
        Assert.Equal("aborted", (await ManagementSession.JsonAsync(afterCancel)).GetProperty("status").GetString());

        async Task<Guid> StartAsync()
        {
            using var created = await job.SendAsync(HttpMethod.Post, "/job/artifacts/uploads",
                new { fileName = "result.json", sizeBytes = 2, contentType = "application/json", kind = "detection-results" });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            await contract.AssertMatchesAsync(created);
            var body = await ManagementSession.JsonAsync(created);
            var id = body.GetProperty("uploadId").GetGuid();
            Assert.Equal($"{StaffSession.Prefix}/job/artifacts/uploads/{id}", created.Headers.Location?.OriginalString);
            Assert.Equal(1, body.GetProperty("partCount").GetInt32());
            return id;
        }
    }
}
