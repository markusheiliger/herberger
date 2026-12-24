namespace Herberger.Platform.Api.Initialization;

/// <summary>Shares the current one-shot result with the serving process.</summary>
public sealed class InitializationState(string path)
{
    public const string InProgress = "initializing";
    public const string Succeeded = "succeeded";

    public static InitializationState ForStamp() => new(
        Environment.GetEnvironmentVariable("HERBERGER_INITIALIZATION_STATE")
        ?? Path.Combine(AppContext.BaseDirectory, "initialization.state"));

    public async Task<string> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var state = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            return state switch
            {
                InProgress or Succeeded or InitializeCommand.ConfigurationStep or InitializeCommand.MigrationsStep
                    or InitializeCommand.ObjectStoreStep or InitializeCommand.ClubStep => state,
                _ => "initialization-state",
            };
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return InProgress;
        }
    }

    public async Task WriteAsync(string state, CancellationToken cancellationToken)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, state, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
