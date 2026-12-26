using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Herberger.Platform.Domain.Common;
using Herberger.Platform.Domain.Members;
using Herberger.Platform.Persistence.Members.Tokens;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Api.Authentication;

/// <summary>A newly created token: the value to email and the hash to store.</summary>
public sealed record IssuedMemberToken(Guid Id, string Token, byte[] Hash, DateTimeOffset ExpiresAt);

/// <summary>
/// Single-use invitation and recovery tokens: 256 random bits, stored only as SHA-256, valid for 7 days
/// (invitation) or 1 hour (recovery) (research R2).
/// </summary>
public sealed class MemberTokenService(TimeProvider time)
{
    public static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(7);
    public static readonly TimeSpan RecoveryLifetime = TimeSpan.FromHours(1);

    public IssuedMemberToken Create(MemberTokenPurpose purpose)
    {
        var lifetime = purpose switch
        {
            MemberTokenPurpose.Invitation => InvitationLifetime,
            MemberTokenPurpose.Recovery => RecoveryLifetime,
            _ => throw new ArgumentOutOfRangeException(nameof(purpose)),
        };
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return new IssuedMemberToken(Ids.New(time), token, Hash(token), time.GetUtcNow() + lifetime);
    }

    /// <summary>Creates a token for a member and stores its hash in the caller's transaction.</summary>
    public async Task<IssuedMemberToken> IssueAsync(DbSession session, Guid memberId, MemberTokenPurpose purpose, CancellationToken cancellationToken)
    {
        var issued = Create(purpose);
        await new InsertMemberTokenCommand(issued.Id, memberId, purpose, issued.Hash, issued.ExpiresAt)
            .ExecuteAsync(session, cancellationToken).ConfigureAwait(false);
        return issued;
    }

    /// <summary>Uses a token once; returns its member, or null when it is unknown, used or expired.</summary>
    public Task<Guid?> ConsumeAsync(DbSession session, string token, MemberTokenPurpose purpose, CancellationToken cancellationToken) =>
        string.IsNullOrEmpty(token) || token.Length > 100
            ? Task.FromResult<Guid?>(null)
            : new ConsumeMemberTokenCommand(Hash(token), purpose, time.GetUtcNow()).ExecuteAsync(session, cancellationToken);

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
