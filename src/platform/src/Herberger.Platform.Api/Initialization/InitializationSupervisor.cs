using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace Herberger.Platform.Api.Initialization;

internal static class InitializationSupervisor
{
    internal const string FailurePrefix = "Initialization failed at step '";

    public static async Task<int> RunAsync()
    {
        var directory = Environment.GetEnvironmentVariable("Herberger__Bootstrap__Directory");
        if (string.IsNullOrWhiteSpace(directory))
        {
            await Console.Error.WriteLineAsync("Herberger__Bootstrap__Directory is required by the init supervisor.").ConfigureAwait(false);
            return 1;
        }

        string? completed = ReadMarker()?.StartupId;
        while (true)
        {
            var startup = ReadRequest();
            if (!string.IsNullOrWhiteSpace(startup) && startup != completed)
            {
                WriteMarker(startup, "running", null);
                var (exitCode, step) = await InitializeAsync().ConfigureAwait(false);
                WriteMarker(startup, exitCode == 0 ? "succeeded" : step is null ? "exited" : "failed", step);
                await Console.Out.WriteLineAsync($"Initialization for startup {startup} exited with code {exitCode}.").ConfigureAwait(false);
                completed = startup;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
        }

        StartupMarker? ReadMarker()
        {
            try
            {
                return BootstrapFiles.Read<StartupMarker>(directory, BootstrapFiles.Result) is { State: not "running" } marker
                    ? marker
                    : null;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (JsonException)
            {
                Console.Error.WriteLine("The previous bootstrap result was malformed; the current startup will be initialized again.");
                return null;
            }
        }

        string? ReadRequest()
        {
            try
            {
                return BootstrapFiles.Read<StartupRequest>(directory, BootstrapFiles.Request)?.StartupId;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }

        void WriteMarker(string startup, string state, string? step) =>
            BootstrapFiles.Write(directory, BootstrapFiles.Result, new StartupMarker(startup, state, step, DateTimeOffset.UtcNow));
    }

    private static async Task<(int ExitCode, string? Step)> InitializeAsync()
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        }

        start.ArgumentList.Add("initialize");
        using var child = Process.Start(start) ?? throw new InvalidOperationException("The initialize process could not be started.");
        string? step = null;
        while (await child.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            await Console.Error.WriteLineAsync(line).ConfigureAwait(false);
            if (line.StartsWith(FailurePrefix, StringComparison.Ordinal))
            {
                var end = line.IndexOf('\'', FailurePrefix.Length);
                if (end > FailurePrefix.Length)
                {
                    step = line[FailurePrefix.Length..end];
                }
            }
        }

        await child.WaitForExitAsync().ConfigureAwait(false);
        return (child.ExitCode, step);
    }
}
