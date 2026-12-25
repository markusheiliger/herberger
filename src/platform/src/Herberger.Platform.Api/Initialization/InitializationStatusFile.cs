using Herberger.Platform.Api.Readiness;

namespace Herberger.Platform.Api.Initialization;

internal static class InitializationStatusFile
{
    private const string Running = "running";

    private static string? Path => Environment.GetEnvironmentVariable("HERBERGER_INITIALIZATION_STATUS_FILE");

    public static void Start() => Write(Running);

    public static void Finish(string? failedStep)
    {
        if (Path is not { Length: > 0 } path)
        {
            return;
        }

        if (failedStep is null)
        {
            File.Delete(path);
        }
        else
        {
            Write(failedStep);
        }
    }

    public static ReadinessReport? Read()
    {
        if (Path is not { Length: > 0 } path)
        {
            return null;
        }

        try
        {
            return File.ReadAllText(path) switch
            {
                Running => new ReadinessReport(ReadinessReport.Initializing, "bootstrap"),
                (InitializeCommand.ConfigurationStep or InitializeCommand.MigrationsStep or
                    InitializeCommand.ObjectStoreStep or InitializeCommand.ClubStep) and var step =>
                    new ReadinessReport(ReadinessReport.InitializationFailed, step),
                _ => new ReadinessReport(ReadinessReport.InitializationFailed, "bootstrap"),
            };
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (IOException)
        {
            return new ReadinessReport(ReadinessReport.DependencyUnavailable, "bootstrap");
        }
        catch (UnauthorizedAccessException)
        {
            return new ReadinessReport(ReadinessReport.DependencyUnavailable, "bootstrap");
        }
    }

    private static void Write(string state)
    {
        if (Path is { Length: > 0 } path)
        {
            var pending = path + ".tmp";
            File.WriteAllText(pending, state);
            File.Move(pending, path, overwrite: true);
        }
    }
}
