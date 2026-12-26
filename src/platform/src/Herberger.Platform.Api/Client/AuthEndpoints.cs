using System.Buffers.Text;
using System.Security.Cryptography;
using Herberger.Platform.Api.Authentication;
using Herberger.Platform.Api.Authorization;
using Herberger.Platform.Api.Management;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Members;
using Herberger.Platform.Persistence.Members.RefreshTokens;
using Herberger.Platform.Persistence.Sql;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Api.Client;

/// <summary>
/// The desktop Client's sign-in (contracts/client-api.md § Session, research R2): a one-hour bearer access token
/// and a 14-day refresh token stored only as its SHA-256 hash, rotated on every use. A revoked member gets 401.
/// </summary>
public static class AuthEndpoints
{
    public static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(14);
    private const string SignInFailed = "The email address or password is incorrect. After several failed attempts, wait a few minutes before trying again.";
    private const string RefreshFailed = "Your session has ended. Sign in again.";

    public static RouteGroupBuilder MapClientAuth(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        var auth = group.MapGroup("/auth").AllowAnonymous();
        auth.MapPost("/token", TokenAsync).Produces<TokenResponse>();
        auth.MapPost("/refresh", RefreshAsync).Produces<TokenResponse>();
        auth.MapPost("/logout", LogoutAsync).Produces(StatusCodes.Status204NoContent);
        return group;
    }

    private static async Task<IResult> TokenAsync(
        TokenRequest request, UserManager<Member> users, PlatformDatabase database, IOptionsMonitor<BearerTokenOptions> bearer, TimeProvider time,
        HttpContext http, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
        {
            return FieldErrors.ForField(string.IsNullOrWhiteSpace(request.Email) ? "email" : "password", "Enter your email address and password.");
        }

        var member = await users.FindByEmailAsync(request.Email.Trim()).ConfigureAwait(false);
        if (member is null || member.Status != MemberStatus.Active || await users.IsLockedOutAsync(member).ConfigureAwait(false))
        {
            return await Denials.UnauthenticatedAsync(http, SignInFailed).ConfigureAwait(false);
        }

        if (!await users.CheckPasswordAsync(member, request.Password).ConfigureAwait(false))
        {
            await users.AccessFailedAsync(member).ConfigureAwait(false);
            return await Denials.UnauthenticatedAsync(http, SignInFailed).ConfigureAwait(false);
        }

        if (member.AccessFailedCount > 0)
        {
            await users.ResetAccessFailedCountAsync(member).ConfigureAwait(false);
        }

        var refreshToken = NewRefreshToken();
        var issued = await database.WriteAsync(
            s => new IssueRefreshTokenCommand(
                    Ids.New(time), member.Id, member.SecurityStamp, MemberTokenService.Hash(refreshToken), time.GetUtcNow() + RefreshTokenLifetime, time.GetUtcNow())
                .ExecuteAsync(s, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return issued == 1
            ? TypedResults.Ok(IssueAccessToken(member, refreshToken, bearer, time))
            : await Denials.UnauthenticatedAsync(http, SignInFailed).ConfigureAwait(false);
    }

    private static async Task<IResult> RefreshAsync(
        RefreshRequest request, PlatformDatabase database, IOptionsMonitor<BearerTokenOptions> bearer, TimeProvider time,
        HttpContext http, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.RefreshToken) || request.RefreshToken.Length > 100)
        {
            return await Denials.UnauthenticatedAsync(http, RefreshFailed).ConfigureAwait(false);
        }

        var next = NewRefreshToken();
        var member = await database.WriteAsync(
            async s =>
            {
                var memberId = await new RotateRefreshTokenCommand(
                    MemberTokenService.Hash(request.RefreshToken), Ids.New(time), MemberTokenService.Hash(next), time.GetUtcNow() + RefreshTokenLifetime,
                    time.GetUtcNow()).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
                return memberId is null ? null : await GetMemberForAuthQuery.ById(memberId.Value).ExecuteAsync(s, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        if (member is not { Status: MemberStatus.Active })
        {
            return await Denials.UnauthenticatedAsync(http, RefreshFailed).ConfigureAwait(false);
        }

        return TypedResults.Ok(IssueAccessToken(member, next, bearer, time));
    }

    /// <summary>Always 204, whether or not the token was valid.</summary>
    private static async Task<IResult> LogoutAsync(RefreshRequest request, PlatformDatabase database, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(request.RefreshToken) && request.RefreshToken.Length <= 100)
        {
            await database.WriteAsync(
                s => new RevokeRefreshTokenCommand(MemberTokenService.Hash(request.RefreshToken), time.GetUtcNow()).ExecuteAsync(s, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        return TypedResults.NoContent();
    }

    private static TokenResponse IssueAccessToken(Member member, string refreshToken, IOptionsMonitor<BearerTokenOptions> bearer, TimeProvider time)
    {
        var options = bearer.Get(PlatformClaims.ClientScheme);
        var now = time.GetUtcNow();
        var properties = new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now + ClientBearerSetup.AccessTokenLifetime };
        var ticket = new AuthenticationTicket(
            PlatformClaims.ForMember(member.Id, member.SecurityStamp, PlatformClaims.ClientScheme), properties, PlatformClaims.ClientScheme);
        return new TokenResponse(
            "Bearer",
            options.BearerTokenProtector.Protect(ticket),
            (long)ClientBearerSetup.AccessTokenLifetime.TotalSeconds,
            refreshToken);
    }

    private static string NewRefreshToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
}
