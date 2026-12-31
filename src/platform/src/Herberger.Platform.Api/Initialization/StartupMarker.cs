using System.Text.Json;

namespace Herberger.Platform.Api.Initialization;

/// <summary>The result of the one-shot initialization process for a single Platform startup.</summary>
internal sealed record StartupMarker(string StartupId, string State, string? FailedStep, DateTimeOffset WrittenAt)
{
    public const string DirectorySetting = "Herberger:Bootstrap:Directory";
    public const string DefaultDirectory = "/var/lib/herberger/bootstrap";
    public const string StartupFile = "startup-id";
    public const string ResultFile = "result.json";
    public const string FailureFileVariable = "HERBERGER_INITIALIZE_FAILURE_FILE";

    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Exited = "exited";

    private static readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public bool IsValid =>
        !string.IsNullOrWhiteSpace(StartupId) && WrittenAt != default
        && (State == Failed
            ? InitializeCommand.IsStep(FailedStep)
            : (State is Running or Succeeded or Exited) && FailedStep is null);

    public static async Task<StartupMarker> ReadAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var marker = await JsonSerializer.DeserializeAsync<StartupMarker>(stream, _json, cancellationToken).ConfigureAwait(false);
        return marker is { IsValid: true } ? marker : throw new JsonException("The startup marker is invalid.");
    }

    public void WriteTo(string directory) => WriteAtomically(Path.Combine(directory, ResultFile), JsonSerializer.Serialize(this, _json));

    public static void WriteAtomically(string path, string value)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, value);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static string? GetDirectory(IConfiguration configuration, IHostEnvironment environment) =>
        configuration[DirectorySetting] ?? (environment.IsDevelopment() || environment.IsEnvironment("Testing") ? null : DefaultDirectory);
}
