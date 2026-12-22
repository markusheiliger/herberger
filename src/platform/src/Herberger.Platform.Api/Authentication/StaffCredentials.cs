using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Herberger.Platform.Api.Authentication;

/// <summary>
/// Staff Manager secrets (<c>hm_</c>) and job credentials (<c>hj_</c>): 256 random bits, shown to the caller once and
/// stored only as their SHA-256 hash (research R3).
/// </summary>
public static class StaffCredentials
{
    public const string ManagerPrefix = "hm_";
    public const string JobPrefix = "hj_";

    public static (string Secret, byte[] Hash) NewManagerSecret() => New(ManagerPrefix);

    public static (string Secret, byte[] Hash) NewJobCredential() => New(JobPrefix);

    public static byte[] Hash(string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return SHA256.HashData(Encoding.UTF8.GetBytes(secret));
    }

    /// <summary>The bearer secret with the given prefix from the Authorization header, or null.</summary>
    public static string? FromHeader(string? authorization, string prefix)
    {
        const string bearer = "Bearer ";
        if (authorization is null || !authorization.StartsWith(bearer, StringComparison.Ordinal))
        {
            return null;
        }

        var secret = authorization[bearer.Length..].Trim();
        return secret.StartsWith(prefix, StringComparison.Ordinal) && secret.Length > prefix.Length && secret.Length <= 128 ? secret : null;
    }

    private static (string Secret, byte[] Hash) New(string prefix)
    {
        var secret = prefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return (secret, Hash(secret));
    }
}
