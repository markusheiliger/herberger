using Herberger.Platform.Api.Readiness;

namespace Herberger.Platform.Api.Initialization;

internal static partial class InitializationStatusFile
{
    private const string Running = "running";
    private const string Succeeded = "succeeded";
    private static string? _platformAttempt;

    private static string? Path => Environment.GetEnvironmentVariable("HERBERGER_INITIALIZATION_STATUS_FILE");

    public static void StartPlatform()
    {
        if (Path is { Length: > 0 } path)
        {
            _platformAttempt = Guid.NewGuid().ToString("N");
            Write(path + ".attempt", _platformAttempt);
        }
    }

    public static string? Start()
    {
        if (Path is not { Length: > 0 } path)
        {
            return null;
        }

        var attempt = Environment.GetEnvironmentVariable("HERBERGER_INITIALIZATION_ATTEMPT")
            ?? File.ReadAllText(path + ".attempt");
        Finish(attempt, Running);
        return attempt;
    }

    public static void Finish(string? attempt, string? failedStep)
    {
        if (attempt is not null && Path is { Length: > 0 } path)
        {
            Write(path, $"{attempt}:{failedStep ?? Succeeded}");
        }
    }

    public static ReadinessReport? Read(ILogger logger) =>
        Path is { Length: > 0 } path ? Read(logger, path, _platformAttempt, File.ReadAllText) : null;

    internal static ReadinessReport? Read(ILogger logger, string path, string? attempt, Func<string, string> readStatus)
    {
        try
        {
            var status = readStatus(path);
            var separator = status.IndexOf(':', StringComparison.Ordinal);
            if (separator < 0 || attempt is null || status[..separator] != attempt)
            {
                return new ReadinessReport(ReadinessReport.Initializing, "bootstrap");
            }

            return status[(separator + 1)..] switch
            {
                Succeeded => null,
                Running => new ReadinessReport(ReadinessReport.Initializing, "bootstrap"),
                (InitializeCommand.ConfigurationStep or InitializeCommand.MigrationsStep or
                    InitializeCommand.ObjectStoreStep or InitializeCommand.ClubStep) and var step =>
                    new ReadinessReport(ReadinessReport.InitializationFailed, step),
                _ => new ReadinessReport(ReadinessReport.InitializationFailed, "bootstrap"),
            };
        }
        catch (FileNotFoundException)
        {
            return new ReadinessReport(ReadinessReport.Initializing, "bootstrap");
        }
        catch (IOException)
        {
            LogReadFailure(logger, "I/O error");
            return new ReadinessReport(ReadinessReport.DependencyUnavailable, "bootstrap");
        }
        catch (UnauthorizedAccessException)
        {
            LogReadFailure(logger, "permission denied");
            return new ReadinessReport(ReadinessReport.DependencyUnavailable, "bootstrap");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The bootstrap status file could not be read: {Reason}")]
    private static partial void LogReadFailure(ILogger logger, string reason);

    private static void Write(string path, string state)
    {
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(pending, state);
        File.Move(pending, path, overwrite: true);
    }
}
