using System.Security.Claims;
using System.Text.Encodings.Web;
using Herberger.Platform.Domain.Processing;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Staff;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Api.Authentication;

/// <summary>
/// Authenticates Staff Manager secrets and job credentials against PostgreSQL on every request, so revocation and
/// the end of an attempt take effect immediately (research R3, FR-029). A job credential works only while its
/// attempt is open and its claim hasn't expired; once the attempt ended with a reported outcome, it still works for
/// a repeated <c>POST /job/outcome</c>, which returns the stored outcome (FR-031).
/// </summary>
public sealed class StaffCredentialHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    PlatformDatabase database,
    TimeProvider time)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string AttemptKey = "herberger.job-attempt";
    public const string ManagerKey = "herberger.staff-manager";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var isManager = Scheme.Name == PlatformClaims.StaffManagerScheme;
        var secret = StaffCredentials.FromHeader(
            Request.Headers.Authorization.ToString(),
            isManager ? StaffCredentials.ManagerPrefix : StaffCredentials.JobPrefix);
        if (secret is null)
        {
            return AuthenticateResult.NoResult();
        }

        var hash = StaffCredentials.Hash(secret);
        var now = time.GetUtcNow();
        if (isManager)
        {
            var manager = await database.WriteAsync(
                s => new AuthenticateManagerCommand(hash, now).ExecuteAsync(s, Context.RequestAborted),
                Context.RequestAborted).ConfigureAwait(false);
            if (manager is null)
            {
                return AuthenticateResult.Fail("The Manager secret is unknown or revoked.");
            }

            Context.Items[ManagerKey] = manager;
            return Success(manager.Id, "manager");
        }

        var attempt = await database.ReadAsync(
            s => new GetAttemptByCredentialQuery(hash).ExecuteAsync(s, Context.RequestAborted),
            Context.RequestAborted).ConfigureAwait(false);
        if (attempt is null)
        {
            return AuthenticateResult.Fail("The job credential is unknown or no longer valid.");
        }

        Context.Items[AttemptKey] = attempt;
        return IsUsable(attempt, now)
            ? Success(attempt.Id, "job")
            : AuthenticateResult.Fail("The job credential is unknown or no longer valid.");
    }

    private bool IsUsable(JobAttemptRow attempt, DateTimeOffset now)
    {
        if (!attempt.ManagerActive)
        {
            return false;
        }

        if (attempt.OutcomePayload is not null && Context.GetEndpoint()?.Metadata.GetMetadata<ReplayJobOutcome>() is not null)
        {
            return true;
        }

        return attempt.EndedAt is null
            && !attempt.AnalysisWithdrawn
            && !JobAttempt.IsExpired(attempt.ClaimedAt, attempt.LastProgressAt, now);
    }

    /// <summary>Marks the only route that can authenticate a job credential to replay a stored outcome.</summary>
    internal sealed class ReplayJobOutcome;

    private AuthenticateResult Success(Guid id, string kind)
    {
        var identity = new ClaimsIdentity(
            [new Claim(PlatformClaims.Subject, id.ToString()), new Claim(PlatformClaims.CallerKindClaim, kind)],
            Scheme.Name,
            PlatformClaims.Subject,
            null);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}

public static class StaffCredentialExtensions
{
    public static AuthenticationBuilder AddStaffCredentials(this AuthenticationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder
            .AddScheme<AuthenticationSchemeOptions, StaffCredentialHandler>(PlatformClaims.StaffManagerScheme, null)
            .AddScheme<AuthenticationSchemeOptions, StaffCredentialHandler>(PlatformClaims.JobScheme, null);
    }

    /// <summary>The attempt the job credential of this request belongs to.</summary>
    public static JobAttemptRow GetCurrentAttempt(this HttpContext context) =>
        context?.Items[StaffCredentialHandler.AttemptKey] as JobAttemptRow
        ?? throw new InvalidOperationException("The endpoint does not require a job credential.");

    /// <summary>The Staff Manager registration of this request.</summary>
    public static StaffManagerRow GetCurrentManager(this HttpContext context) =>
        context?.Items[StaffCredentialHandler.ManagerKey] as StaffManagerRow
        ?? throw new InvalidOperationException("The endpoint does not require a Manager secret.");
}
