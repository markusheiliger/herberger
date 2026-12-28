using System.Text.Json;

namespace Herberger.Platform.Api.Initialization;

internal sealed record StartupRequest(string StartupId);

internal sealed record StartupMarker(string StartupId, string State, string? FailedStep, DateTimeOffset WrittenAt);

internal static class BootstrapFiles
{
    public const string DirectoryKey = "Herberger:Bootstrap:Directory";
    public const string StartupIdKey = "Herberger:Bootstrap:StartupId";
    public const string Request = "request.json";
    public const string Result = "result.json";

    private static readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static T? Read<T>(string directory, string file) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(directory, file)), _json);

    public static void Write<T>(string directory, string file, T value)
    {
        var target = Path.Combine(directory, file);
        var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, _json));
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
