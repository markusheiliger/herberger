using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Domain.Authorization;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Email;
using Herberger.Platform.Email.Outbox;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Members.RefreshTokens;
using Herberger.Platform.Persistence.Sql;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;

namespace Herberger.Platform.Api.Management;

/// <summary>
/// The account flows that need no session: sign-in, sign-out, invitation activation and account recovery
/// (contracts/management-api.md). Sign-in uses Identity's password hashing and lockout (research R2).
/// </summary>
public static class AuthEndpoints
{
    private const string SignInFailed = "The email address or password is incorrect. After several failed attempts, wait a few minutes before trying again.";
    private const string LinkInvalid = "This link has expired or was already used. Ask for a new one.";

    public static RouteGroupBuilder MapManagementAuth(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        var auth = group.MapGroup("/auth").AllowAnonymous();
        auth.MapPost("/sign-in", SignInAsync).Produces<MeResponse>();
        auth.MapPost("/sign-out", (Delegate)SignOutAsync).Produces(StatusCodes.Status204NoContent);
        auth.MapPost("/invitations/{token}/activate", ActivateAsync).Produces(StatusCodes.Status204NoContent);
        auth.MapPost("/recovery", RequestRecoveryAsync).Produces(StatusCodes.Status202Accepted);
        auth.MapPost("/recovery/{token}", ResetPasswordAsync).Produces(StatusCodes.Status204NoContent);
        return group;
    }

    private static async Task<IResult> SignInAsync(SignInRequest request, UserManager<Member> users, HttpContext http)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
        {
            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(request.Email))
            {
                errors["email"] = ["Enter your email address."];
            }

            if (string.IsNullOrEmpty(request.Password))
            {
                errors["password"] = ["Enter your password."];
            }

            return ProblemMapping.Validation(errors);
        }

        var member = await users.FindByEmailAsync(request.Email.Trim()).ConfigureAwait(false);
        if (member is null || member.Status != MemberStatus.Active || await users.IsLockedOutAsync(member).ConfigureAwait(false))
        {
            return ProblemMapping.Problem(ProblemTypes.Unauthenticated, SignInFailed);
        }

        if (!await users.CheckPasswordAsync(member, request.Password).ConfigureAwait(false))
        {
            await users.AccessFailedAsync(member).ConfigureAwait(false);
            return ProblemMapping.Problem(ProblemTypes.Unauthenticated, SignInFailed);
        }

        if (member.AccessFailedCount > 0)
        {
            await users.ResetAccessFailedCountAsync(member).ConfigureAwait(false);
        }

        await http.SignInAsync(
            PlatformClaims.ManagementScheme,
            PlatformClaims.ForMember(member.Id, member.SecurityStamp, PlatformClaims.ManagementScheme)).ConfigureAwait(false);
        return TypedResults.Ok(MeResponse.From(member));
    }

    private static async Task<IResult> SignOutAsync(HttpContext http)
    {
        await http.SignOutAsync(PlatformClaims.ManagementScheme).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> ActivateAsync(
        string token, PasswordRequest request, UserManager<Member> users, PlatformDatabase database, MemberTokenService tokens,
        TimeProvider time, HttpContext http, AccessDenialRecorder denials, CancellationToken cancellationToken)
    {
        var invalid = await ValidatePasswordAsync(users, request.Password).ConfigureAwait(false);
        if (invalid is not null)
        {
            return invalid;
        }

        var activated = await database.WriteAsync(
            async session =>
            {
                var memberId = await tokens.ConsumeAsync(session, token, MemberTokenPurpose.Invitation, cancellationToken).ConfigureAwait(false);
                var member = memberId is null
                    ? null
                    : await GetMemberForAuthQuery.ById(memberId.Value).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (member is null || !member.Activate(users.PasswordHasher.HashPassword(member, request.Password!), time.GetUtcNow()).IsSuccess)
                {
                    return false;
                }

                return await new ActivateMemberCommand(member).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        return activated
            ? TypedResults.NoContent()
            : await RejectedLinkAsync(http, denials).ConfigureAwait(false);
    }

    /// <summary>Always 202, so the response never reveals whether an address belongs to a member.</summary>
    private static async Task<IResult> RequestRecoveryAsync(
        RecoveryRequest request, PlatformDatabase database, MemberTokenService tokens, EmailOutbox outbox, CancellationToken cancellationToken)
    {
        if (Member.ValidateEmail(request.Email) is null)
        {
            await database.WriteAsync(
                async session =>
                {
                    var member = await GetMemberForAuthQuery.ByEmail(request.Email!.Trim()).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                    if (member is { Status: MemberStatus.Active })
                    {
                        var issued = await tokens.IssueAsync(session, member.Id, MemberTokenPurpose.Recovery, cancellationToken).ConfigureAwait(false);
                        await outbox.EnqueueAsync(
                            session,
                            EmailTemplate.Recovery,
                            member.Email,
                            new Dictionary<string, string?> { ["displayName"] = member.DisplayName, ["token"] = issued.Token },
                            cancellationToken).ConfigureAwait(false);
                    }
                },
                cancellationToken).ConfigureAwait(false);
        }

        return TypedResults.Accepted((string?)null);
    }

    private static async Task<IResult> ResetPasswordAsync(
        string token, PasswordRequest request, UserManager<Member> users, PlatformDatabase database, MemberTokenService tokens,
        TimeProvider time, HttpContext http, AccessDenialRecorder denials, CancellationToken cancellationToken)
    {
        var invalid = await ValidatePasswordAsync(users, request.Password).ConfigureAwait(false);
        if (invalid is not null)
        {
            return invalid;
        }

        var reset = await database.WriteAsync(
            async session =>
            {
                var memberId = await tokens.ConsumeAsync(session, token, MemberTokenPurpose.Recovery, cancellationToken).ConfigureAwait(false);
                var member = memberId is null
                    ? null
                    : await GetMemberForAuthQuery.ById(memberId.Value).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                if (member is null || !member.ChangePassword(users.PasswordHasher.HashPassword(member, request.Password!)).IsSuccess)
                {
                    return false;
                }

                if (!await new SaveMemberAuthCommand(member, member.Version).ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }

                // A new password signs the member out of the Client everywhere too.
                await new RevokeMemberRefreshTokensCommand(member.Id, time.GetUtcNow()).ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        return reset
            ? TypedResults.NoContent()
            : await RejectedLinkAsync(http, denials).ConfigureAwait(false);
    }

    private static async Task<IResult> RejectedLinkAsync(HttpContext http, AccessDenialRecorder denials)
    {
        await denials.RecordAsync(http, DenialReason.Expired).ConfigureAwait(false);
        return ProblemMapping.Problem(ProblemTypes.NotFound, LinkInvalid);
    }

    private static async Task<IResult?> ValidatePasswordAsync(UserManager<Member> users, string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return FieldErrors.ForField("password", "Enter a password.");
        }

        var template = new Member { Id = Guid.Empty, Email = string.Empty, DisplayName = string.Empty, SecurityStamp = string.Empty };
        var messages = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, template, password).ConfigureAwait(false);
            messages.AddRange(result.Errors.Select(e => e.Description));
        }

        return messages.Count == 0
            ? null
            : ProblemMapping.Validation(new Dictionary<string, string[]> { ["password"] = [.. messages] });
    }
}
