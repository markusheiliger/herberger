using System.Net;
using System.Text.Json;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.ContractTests.Infrastructure;
using Herberger.Platform.Email.Dispatch;
using Herberger.Platform.IntegrationTests.Infrastructure;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Processing.Jobs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Herberger.Platform.IntegrationTests.Processing;

/// <summary>
/// Revoking a Staff Manager ends every open attempt as failed, invalidates its job credentials and queues one
/// revocation email to the registered contact address with no club data (User Story 5 scenario 2, FR-038a).
/// </summary>
[Collection(DependenciesCollection.Name)]
public sealed class ManagerRevocationTests(PostgresFixture postgres, RustFsFixture objectStore)
{
    [Fact]
    public async Task Revocation_ends_open_attempts_invalidates_credentials_and_emails_the_contact()
    {
        const string clubName = "Distinctive Cedar Valley Club";
        const string registrationName = clubName + " garage rig";
        var settings = ManualMaintenance();
        settings["Herberger:Club:Name"] = clubName;
        await using var smtp = new SmtpCaptureServer();
        await using var factory = await PlatformFactory.CreateAsync(
            postgres, objectStore, smtp.Port, settings);
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var otherVideo = await MediaSeed.AcceptedVideoAsync(factory, club.MatchId, club.Coach.Id, [4]);
        var finishedVideo = await MediaSeed.AcceptedVideoAsync(factory, club.MatchId, club.Coach.Id, [5]);
        var (_, first) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var (_, second) = await StaffSeed.JobAsync(factory, otherVideo.Id, club.Coach.Id);
        var (_, finished) = await StaffSeed.JobAsync(factory, finishedVideo.Id, club.Coach.Id);
        await Seed.ExecuteAsync(factory, "UPDATE app.member SET notification_emails_enabled = false");
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id, registrationName);
        var bystander = await StaffSeed.ManagerAsync(factory, club.Administrator.Id, "Other rig");
        using var manager = StaffSession.For(factory, registration.Secret);
        using var otherManager = StaffSession.For(factory, bystander.Secret);
        var (_, credentialA) = await manager.ClaimAsync(first);
        var (_, credentialB) = await manager.ClaimAsync(second);
        var (_, credentialDone) = await manager.ClaimAsync(finished);
        using var done = StaffSession.For(factory, credentialDone);
        var upload = await done.UploadArtifactAsync("detection-results", "{}"u8.ToArray());
        Assert.Equal(HttpStatusCode.OK, (await done.SendAsync(HttpMethod.Post, "/job/outcome",
            new { result = "succeeded", artifactUploadIds = new[] { upload } })).StatusCode);

        using var administrator = await ManagementSession.SignInAsync(factory, club.Administrator);
        Assert.Equal(HttpStatusCode.OK, (await administrator.SendAsync(HttpMethod.Post, $"/staff-managers/{registration.Id}/revoke")).StatusCode);
        using var revokedJob = StaffSession.For(factory, credentialA);
        Assert.Equal(HttpStatusCode.Unauthorized, (await revokedJob.GetAsync("/job")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await manager.GetAsync("/manager/me")).StatusCode);

        var email = await Seed.QueryAsync<(string Recipient, string Model)>(
            factory, "SELECT recipient::text, model::text FROM app.email_delivery WHERE template = 'manager-revoked'");
        Assert.Equal(registration.ContactEmail, email.Recipient, ignoreCase: true);
        Assert.Equal(1L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.email_delivery"));
        using var model = JsonDocument.Parse(email.Model);
        Assert.Empty(model.RootElement.EnumerateObject());
        Assert.Equal(1, await factory.Services.GetRequiredService<EmailDispatcher>()
            .DispatchDueAsync(TestContext.Current.CancellationToken));
        var message = Assert.Single(smtp.Messages);
        Assert.Equal(registration.ContactEmail, message.To.Mailboxes.Single().Address, ignoreCase: true);
        Assert.Equal("Your Staff Manager registration was revoked", message.Subject);
        foreach (var body in new[] { message.HtmlBody, message.TextBody })
        {
            Assert.Contains("Your Staff Manager registration was revoked. Its secret and job credentials no longer work.", body, StringComparison.Ordinal);
            Assert.DoesNotContain("were stopped", body, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var clubData in new[] { registrationName, clubName, "Under 12", "Derby day", "Carl", "Ada", club.VideoId.ToString(), first.ToString() })
        {
            Assert.DoesNotContain(clubData, message.Subject, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(clubData, message.HtmlBody, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(clubData, message.TextBody, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal("claimed", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @first", new { first }));
        Assert.Equal(2, await factory.Services.GetRequiredService<JobCoordinator>().SettleRevokedClaimsAsync(TestContext.Current.CancellationToken));

        var attempts = await Seed.QueryAsync<string[]>(
            factory,
            "SELECT array_agg(result || ':' || coalesce(failure_reason, '') ORDER BY job_id) FROM app.job_attempt WHERE manager_id = @Id AND job_id <> @finished",
            new { registration.Id, finished });
        Assert.All(attempts, a => Assert.Equal("failed:the Staff Manager was revoked", a));
        Assert.Equal(2, attempts.Length);
        foreach (var jobId in new[] { first, second })
        {
            Assert.Equal("available", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId }));
            Assert.Equal(1, await Seed.QueryAsync<int>(factory, "SELECT attempt_count FROM app.job WHERE id = @jobId", new { jobId }));
        }

        Assert.Equal("succeeded", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @finished", new { finished }));
        foreach (var credential in new[] { credentialA, credentialB })
        {
            using var job = StaffSession.For(factory, credential);
            Assert.Equal(HttpStatusCode.Unauthorized, (await job.GetAsync("/job")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await job.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded" })).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await done.SendAsync(HttpMethod.Post, "/job/outcome", new { result = "succeeded" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await otherManager.GetAsync("/manager/me")).StatusCode);
        var staleClaim = await factory.Services.GetRequiredService<JobCoordinator>()
            .ClaimAsync(first, registration.Id, new byte[32], TestContext.Current.CancellationToken);
        Assert.NotEqual(ClaimStatus.Claimed, staleClaim.Status);

        Assert.Equal(1L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.email_delivery"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Claim_maintenance_limits_batches_and_retries_failed_transactions(bool revoked)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), ManualMaintenance());
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var manager = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        var now = factory.Time.GetUtcNow();
        await Seed.ExecuteAsync(factory, """
                WITH analyses AS (
                    INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at)
                    SELECT gen_random_uuid(), @VideoId, @CoachId, 'detecting', @now, @now FROM generate_series(1, 103)
                    RETURNING id
                ), jobs AS (
                    INSERT INTO app.job (id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu, state, attempt_count, created_at)
                    SELECT gen_random_uuid(), id, 'detection', 1, 100, false, 'claimed', 1, @now FROM analyses
                    RETURNING id
                )
                INSERT INTO app.job_attempt (id, job_id, attempt_number, manager_id, credential_hash, claimed_at)
                SELECT gen_random_uuid(), id, 1, @ManagerId, uuid_send(id), @now FROM jobs
                """, new { club.VideoId, CoachId = club.Coach.Id, ManagerId = manager.Id, now });
        var coordinator = factory.Services.GetRequiredService<JobCoordinator>();
        using var admin = await ManagementSession.SignInAsync(factory, club.Administrator);
        if (revoked)
        {
            using var response = await admin.SendAsync(HttpMethod.Post, $"/staff-managers/{manager.Id}/revoke");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("pending", (await ManagementSession.JsonAsync(response)).GetProperty("settlementStatus").GetString());
            using var staff = StaffSession.For(factory, manager.Secret);
            Assert.Equal(HttpStatusCode.Unauthorized, (await staff.GetAsync("/manager/me")).StatusCode);
        }
        else
        {
            factory.Time.Advance(TimeSpan.FromMinutes(5));
        }

        await Seed.ExecuteAsync(factory, "ALTER TABLE app.job ADD CONSTRAINT test_stop_settlement CHECK (state <> 'available') NOT VALID");
        await Assert.ThrowsAsync<PostgresException>(SweepAsync);
        Assert.Equal(103L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job_attempt WHERE ended_at IS NULL"));
        if (revoked)
        {
            Assert.Equal("retrying", await SettlementStatusAsync());
        }
        await Seed.ExecuteAsync(factory, "ALTER TABLE app.job DROP CONSTRAINT test_stop_settlement");

        Assert.Equal(100, await SweepAsync());
        Assert.Equal(3L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job_attempt WHERE ended_at IS NULL"));
        if (revoked)
        {
            Assert.Equal("pending", await SettlementStatusAsync());
        }
        Assert.Equal(3, await SweepAsync());
        Assert.Equal(0, await SweepAsync());
        if (revoked)
        {
            Assert.Equal("completed", await SettlementStatusAsync());
        }

        Task<int> SweepAsync() => revoked ? coordinator.SettleRevokedClaimsAsync(ct) : coordinator.ExpireStaleClaimsAsync(ct);

        async Task<string?> SettlementStatusAsync()
        {
            using var response = await admin.SendAsync(HttpMethod.Get, $"/staff-managers/{manager.Id}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await ResponseSchemaValidator.Management.AssertMatchesAsync(response);
            return (await ManagementSession.JsonAsync(response)).GetProperty("settlementStatus").GetString();
        }
    }

    private static Dictionary<string, string?> ManualMaintenance() => new()
    {
        ["Herberger:Jobs:ExpirySweepEnabled"] = "false",
        ["Herberger:Jobs:MaintenanceEnabled"] = "false",
    };

    [Fact]
    public async Task Revocation_between_authentication_and_claim_records_one_denial_without_creating_an_attempt()
    {
        await using var prepared = await PlatformFactory.CreateAsync(postgres, objectStore, SmtpCaptureServer.UnreachablePort(), ManualMaintenance());
        var boundary = new RevokeBeforeClaimHandler();
        await using var factory = new PlatformFactory(prepared.Dependencies, ManualMaintenance(),
            services => services.AddSingleton<IAuthorizationMiddlewareResultHandler>(boundary));
        var club = await StaffSeed.ClubAsync(factory, [1, 2, 3]);
        var (_, jobId) = await StaffSeed.JobAsync(factory, club.VideoId, club.Coach.Id);
        var registration = await StaffSeed.ManagerAsync(factory, club.Administrator.Id);
        boundary.RevokedBy = club.Administrator.Id;
        using var manager = StaffSession.For(factory, registration.Secret);
        using var response = await manager.SendAsync(HttpMethod.Post, $"/manager/jobs/{jobId}/claims");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await ResponseSchemaValidator.Staff.AssertMatchesAsync(response);
        var problem = await ManagementSession.JsonAsync(response);
        Assert.Contains("Ask a club administrator", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(1, boundary.Revocations);
        Assert.Equal(0L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.job_attempt WHERE job_id = @jobId", new { jobId }));
        Assert.Equal("available", await Seed.QueryAsync<string>(factory, "SELECT state FROM app.job WHERE id = @jobId", new { jobId }));
        Assert.Equal(1L, await Seed.QueryAsync<long>(factory, "SELECT count(*) FROM app.access_denial"));
        var denial = await Seed.QueryAsync<(string Kind, Guid CallerId, string Operation, string Reason)>(
            factory, "SELECT caller_kind, caller_id, operation, reason FROM app.access_denial");
        Assert.Equal(("manager", registration.Id, "POST /api/staff/v1/manager/jobs/{jobId:guid}/claims", "unauthenticated"), denial);
    }

    private sealed class RevokeBeforeClaimHandler : IAuthorizationMiddlewareResultHandler
    {
        public Guid RevokedBy { get; set; }

        public int Revocations { get; private set; }

        public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(authorizeResult);
            if (HttpMethods.IsPost(context.Request.Method) && context.Request.Path.Value!.EndsWith("/claims", StringComparison.Ordinal))
            {
                Assert.True(authorizeResult.Succeeded);
                Assert.True(context.User.Identity!.IsAuthenticated);
                var coordinator = context.RequestServices.GetRequiredService<JobCoordinator>();
                Assert.True(await context.RequestServices.GetRequiredService<PlatformDatabase>().WriteAsync(
                    session => coordinator.RevokeManagerAsync(session, context.GetCurrentManager().Id, RevokedBy, context.RequestAborted),
                    context.RequestAborted));
                Revocations++;
            }

            await new DenialResultHandler(context.RequestServices.GetRequiredService<AccessDenialRecorder>())
                .HandleAsync(next, context, policy, authorizeResult);
        }
    }
}
