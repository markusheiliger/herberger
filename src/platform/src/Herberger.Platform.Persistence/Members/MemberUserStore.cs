using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Sql;
using Microsoft.AspNetCore.Identity;

namespace Herberger.Platform.Persistence.Members;

/// <summary>
/// Identity's user, password, email, security-stamp and lockout stores over Dapper. There is no role store:
/// administrator access is <see cref="Member.IsAdministrator"/> (research R2). Members are created by the
/// invitation flow, not through Identity.
/// </summary>
public sealed class MemberUserStore(PlatformDatabase database) :
    IUserPasswordStore<Member>,
    IUserEmailStore<Member>,
    IUserSecurityStampStore<Member>,
    IUserLockoutStore<Member>
{
    public void Dispose()
    {
    }

    public Task<string> GetUserIdAsync(Member user, CancellationToken cancellationToken) =>
        Task.FromResult(Require(user).Id.ToString());

    public Task<string?> GetUserNameAsync(Member user, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(Require(user).Email);

    public Task SetUserNameAsync(Member user, string? userName, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<string?> GetNormalizedUserNameAsync(Member user, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(Require(user).Email.ToUpperInvariant());

    public Task SetNormalizedUserNameAsync(Member user, string? normalizedName, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<IdentityResult> CreateAsync(Member user, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Members are created through invitations.");

    public async Task<IdentityResult> UpdateAsync(Member user, CancellationToken cancellationToken)
    {
        var saved = await database.WriteAsync(
            session => new SaveMemberAuthCommand(Require(user)).ExecuteAsync(session, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return saved ? IdentityResult.Success : IdentityResult.Failed(new IdentityError { Code = "NotFound", Description = "The member no longer exists." });
    }

    public Task<IdentityResult> DeleteAsync(Member user, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Members are revoked, never deleted.");

    public Task<Member?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        Guid.TryParse(userId, out var id)
            ? database.ReadAsync(s => GetMemberForAuthQuery.ById(id).ExecuteAsync(s, cancellationToken), cancellationToken)
            : Task.FromResult<Member?>(null);

    public Task<Member?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) =>
        FindByEmailAsync(normalizedUserName, cancellationToken);

    public Task SetPasswordHashAsync(Member user, string? passwordHash, CancellationToken cancellationToken)
    {
        Require(user).PasswordHash = passwordHash;
        return Task.CompletedTask;
    }

    public Task<string?> GetPasswordHashAsync(Member user, CancellationToken cancellationToken) =>
        Task.FromResult(Require(user).PasswordHash);

    public Task<bool> HasPasswordAsync(Member user, CancellationToken cancellationToken) =>
        Task.FromResult(Require(user).PasswordHash is not null);

    public Task SetEmailAsync(Member user, string? email, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(email);
        Require(user).Email = email;
        return Task.CompletedTask;
    }

    public Task<string?> GetEmailAsync(Member user, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(Require(user).Email);

    public Task<bool> GetEmailConfirmedAsync(Member user, CancellationToken cancellationToken) =>
        Task.FromResult(Require(user).Status != MemberStatus.Invited);

    public Task SetEmailConfirmedAsync(Member user, bool confirmed, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<Member?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        database.ReadAsync(s => GetMemberForAuthQuery.ByEmail(normalizedEmail).ExecuteAsync(s, cancellationToken), cancellationToken);

    public Task<string?> GetNormalizedEmailAsync(Member user, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(Require(user).Email.ToUpperInvariant());

    public Task SetNormalizedEmailAsync(Member user, string? normalizedEmail, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SetSecurityStampAsync(Member user, string stamp, CancellationToken cancellationToken)
    {
        Require(user).SecurityStamp = stamp;
        return Task.CompletedTask;
    }

    public Task<string?> GetSecurityStampAsync(Member user, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(Require(user).SecurityStamp);

    public Task<DateTimeOffset?> GetLockoutEndDateAsync(Member user, CancellationToken cancellationToken) =>
        Task.FromResult(Require(user).LockoutEnd);

    public Task SetLockoutEndDateAsync(Member user, DateTimeOffset? lockoutEnd, CancellationToken cancellationToken)
    {
        Require(user).LockoutEnd = lockoutEnd;
        return Task.CompletedTask;
    }

    public Task<int> IncrementAccessFailedCountAsync(Member user, CancellationToken cancellationToken) =>
        Task.FromResult(++Require(user).AccessFailedCount);

    public Task ResetAccessFailedCountAsync(Member user, CancellationToken cancellationToken)
    {
        Require(user).AccessFailedCount = 0;
        return Task.CompletedTask;
    }

    public Task<int> GetAccessFailedCountAsync(Member user, CancellationToken cancellationToken) =>
        Task.FromResult(Require(user).AccessFailedCount);

    public Task<bool> GetLockoutEnabledAsync(Member user, CancellationToken cancellationToken) => Task.FromResult(true);

    public Task SetLockoutEnabledAsync(Member user, bool enabled, CancellationToken cancellationToken) => Task.CompletedTask;

    private static Member Require(Member user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user;
    }
}
