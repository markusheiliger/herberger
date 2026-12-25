using System.Net;
using Herberger.Platform.ContractTests.Infrastructure;

namespace Herberger.Platform.ContractTests.Staff;

[Collection(ContractDependenciesCollection.Name)]
public sealed class ArtifactUploadContractTests(PostgresFixture postgres, RustFsFixture objectStore)
{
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
