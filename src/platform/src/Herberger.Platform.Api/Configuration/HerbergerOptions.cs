using System.Net;
using Herberger.Platform.Domain.Media;
using Herberger.Platform.Domain.Processing;

namespace Herberger.Platform.Api.Configuration;

/// <summary>Operator configuration from contracts/operations.md (the <c>Herberger</c> section).</summary>
public sealed class HerbergerOptions
{
    public const string Section = "Herberger";

    public ClubOptions Club { get; set; } = new();

    public string? PublicBaseUrl { get; set; }

    public DatabaseOptions Database { get; set; } = new();

    public MediaLimits Media { get; set; } = new();

    /// <summary>The resource needs declared on new jobs, per kind (FR-028a), bound from <c>Herberger:Jobs</c>.</summary>
    public JobResourceDefaults Jobs { get; set; } = new();

    public ReverseProxyOptions ReverseProxy { get; set; } = new();

    public static bool IsHttpsOrigin(string? value)
    {
        const string prefix = "https://";
        if (value is null || !value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
        {
            return false;
        }

        var authority = value.AsSpan(prefix.Length).TrimEnd('/');
        return authority.Length > 0 && value.Length - prefix.Length - authority.Length <= 1
            && !authority.ContainsAny("/\\?#@") && !authority.ContainsAny(" \t\r\n");
    }
}

public sealed class ClubOptions
{
    /// <summary>Required on first initialization.</summary>
    public string? Name { get; set; }

    /// <summary>Required on first initialization; receives the first invitation.</summary>
    public string? FirstAdministratorEmail { get; set; }
}

/// <summary>Where PostgreSQL is. The password always comes from the <c>postgres_password</c> secret.</summary>
public sealed class DatabaseOptions
{
    public string Host { get; set; } = "postgres";

    public int Port { get; set; } = 5432;

    public string Name { get; set; } = "herberger";

    public string UserName { get; set; } = "herberger";
}

public sealed class ReverseProxyOptions
{
    /// <summary>Accept forwarded headers from the operator's reverse proxy instead of terminating TLS.</summary>
    public bool Trusted { get; set; }

    /// <summary>The immediate proxy's IP address as seen by Kestrel.</summary>
    public string? TrustedPeer { get; set; }

    public IPAddress? GetTrustedPeer() =>
        IPAddress.TryParse(TrustedPeer, out var peer) && !peer.Equals(IPAddress.Any) && !peer.Equals(IPAddress.IPv6Any)
            ? peer
            : null;
}
