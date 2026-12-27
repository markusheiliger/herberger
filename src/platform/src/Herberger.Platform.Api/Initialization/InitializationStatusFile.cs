using Herberger.Platform.Api.Readiness;

namespace Herberger.Platform.Api.Initialization;

internal static partial class InitializationStatusFile
{
    private const string Running = "running";
    private const string Succeeded = "succeeded";
    private const string ProcessExit = "process-exit";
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
            if (separator != 32 || !Guid.TryParseExact(status.AsSpan(0, separator), "N", out _))
            {
                return MalformedStatus(logger);
            }

            var state = status[(separator + 1)..];
            if (state is not (Succeeded or Running or ProcessExit or InitializeCommand.ConfigurationStep or
                InitializeCommand.MigrationsStep or InitializeCommand.ObjectStoreStep or InitializeCommand.ClubStep))
            {
                return MalformedStatus(logger);
            }

            if (status[..separator] != attempt)
            {
                return new ReadinessReport(ReadinessReport.Initializing, "bootstrap");
            }

            return state switch
            {
                Succeeded => null,
                Running => new ReadinessReport(ReadinessReport.Initializing, "bootstrap"),
                var step => new ReadinessReport(ReadinessReport.InitializationFailed, step),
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

    private static ReadinessReport MalformedStatus(ILogger logger)
    {
        LogMalformedStatus(logger);
        return new ReadinessReport(ReadinessReport.InitializationFailed, "bootstrap");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The bootstrap status file contains a malformed status.")]
    private static partial void LogMalformedStatus(ILogger logger);

    private static void Write(string path, string state)
    {
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(pending, state);
        File.Move(pending, path, overwrite: true);
    }
}
