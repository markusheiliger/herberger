using Herberger.Platform.Domain.Media;
using Herberger.Platform.Domain.Processing;

namespace Herberger.Platform.Api.Configuration;

/// <summary>Operator configuration from contracts/operations.md (the <c>Herberger</c> section).</summary>
public sealed class HerbergerOptions
{
    public const string Section = "Herberger";

    public ClubOptions Club { get; set; } = new();

    /// <summary>The required HTTPS origin used by external callers. The Platform is hosted at the root.</summary>
    public Uri? PublicBaseUrl { get; set; }

    public DatabaseOptions Database { get; set; } = new();

    public MediaLimits Media { get; set; } = new();

    /// <summary>The resource needs declared on new jobs, per kind (FR-028a), bound from <c>Herberger:Jobs</c>.</summary>
    public JobResourceDefaults Jobs { get; set; } = new();

    public ReverseProxyOptions ReverseProxy { get; set; } = new();

    internal static bool ValidPublicBaseUrl(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !uri.IsWellFormedOriginalString() || uri.Query.Length != 0 || uri.Fragment.Length != 0)
        {
            return false;
        }

        // Check the supplied path before URI normalization can collapse dot segments.
        var authorityAndPath = uri.OriginalString.AsSpan("https://".Length);
        var pathStart = authorityAndPath.IndexOf('/');
        return !authorityAndPath.Contains('@') && (pathStart < 0 || pathStart == authorityAndPath.Length - 1);
    }

    internal static bool ValidJobResources(JobKindResources resources) => ResourceNeeds.IsValid(resources.CpuCores, resources.MemoryMib);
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

    public string? TrustedPeer { get; set; }
}
