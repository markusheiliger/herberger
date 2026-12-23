using System.Globalization;
using Herberger.Platform.Api.Problems;
using Microsoft.Net.Http.Headers;

namespace Herberger.Platform.Api.Http;

/// <summary>
/// Optimistic concurrency: editable records return an ETag holding their version, and updates must send it in
/// <c>If-Match</c>. A missing header returns 428; a stale one returns 409 (contracts/http-conventions.md).
/// </summary>
public static class ETags
{
    public static string Format(int version) => string.Create(CultureInfo.InvariantCulture, $"\"{version}\"");

    public static void Set(HttpResponse response, int version)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.Headers.ETag = Format(version);
    }

    /// <summary>Reads the expected version from <c>If-Match</c>, or returns the problem to send.</summary>
    public static bool TryGetExpectedVersion(HttpRequest request, out int version, out IResult? problem)
    {
        ArgumentNullException.ThrowIfNull(request);
        version = 0;
        var header = request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(header))
        {
            problem = ProblemMapping.Problem(
                ProblemTypes.PreconditionRequired,
                "Send the record's current ETag in the If-Match header. Reload the record to get it.");
            return false;
        }

        if (EntityTagHeaderValue.TryParse(header, out var tag) && !tag.IsWeak
            && int.TryParse(tag.Tag.AsSpan().Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out version))
        {
            problem = null;
            return true;
        }

        problem = Stale();
        return false;
    }

    public static IResult Stale() => ProblemMapping.Problem(
        ProblemTypes.Conflict,
        "Someone else changed this record. Reload it and try again.",
        new Dictionary<string, object?> { ["staleVersion"] = true });
}
