using Herberger.Platform.Domain.Members;
using Microsoft.AspNetCore.Identity;

namespace Herberger.Platform.Api.Authentication;

/// <summary>Verifies member credentials and resolves lockout state before either API issues a session.</summary>
internal sealed partial class MemberSignIn(UserManager<Member> users, ILogger<MemberSignIn> logger)
{
    internal const string FailureDetail = "The email address or password is incorrect. After several failed attempts, wait a few minutes before trying again.";
    private const int MaxAttempts = 3;

    internal async Task<Member?> AuthenticateAsync(string email, string password, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var member = await users.FindByEmailAsync(email).ConfigureAwait(false);
            if (member is not { Status: MemberStatus.Active, PasswordHash: { } hash }
                || await users.IsLockedOutAsync(member).ConfigureAwait(false))
            {
                return null;
            }

            // CheckPasswordAsync can silently discard a failed rehash write. Handle it with the reset instead.
            var verification = users.PasswordHasher.VerifyHashedPassword(member, hash, password);
            IdentityResult saved;
            if (verification == PasswordVerificationResult.Failed)
            {
                saved = await users.AccessFailedAsync(member).ConfigureAwait(false);
            }
            else if (verification == PasswordVerificationResult.SuccessRehashNeeded)
            {
                member.PasswordHash = users.PasswordHasher.HashPassword(member, password);
                member.AccessFailedCount = 0;
                saved = await users.UpdateSecurityStampAsync(member).ConfigureAwait(false);
            }
            else if (member.AccessFailedCount > 0)
            {
                saved = await users.ResetAccessFailedCountAsync(member).ConfigureAwait(false);
            }
            else
            {
                // No reset to persist; still confirm the verified snapshot is current before issuing a session.
                var current = await users.FindByIdAsync(member.Id.ToString()).ConfigureAwait(false);
                if (current?.Version == member.Version)
                {
                    return current;
                }

                continue;
            }

            if (saved.Succeeded)
            {
                return verification == PasswordVerificationResult.Failed ? null : member;
            }

            var conflict = users.ErrorDescriber.ConcurrencyFailure().Code;
            if (saved.Errors.Any(error => !string.Equals(error.Code, conflict, StringComparison.Ordinal)))
            {
                break;
            }
        }

        LogUnresolvedSignIn(logger);
        return null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Member sign-in could not resolve the persisted authentication state.")]
    private static partial void LogUnresolvedSignIn(ILogger logger);
}
