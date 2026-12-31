using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Herberger.Platform.Api.Initialization;

/// <summary>Runs initialization in a separate process and publishes only a confirmed exit for the announced startup.</summary>
internal static class InitializeSupervisor
{
    public static async Task<int> RunAsync(string[] args)
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(args).Build();
        var directory = configuration[StartupMarker.DirectorySetting] ?? StartupMarker.DefaultDirectory;
        using var stopping = new CancellationTokenSource();
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        string? previous = null;
        try
        {
            while (true)
            {
                var startup = await ReadStartupIdAsync(directory, stopping.Token).ConfigureAwait(false);
                if (startup is not null && startup != previous)
                {
                    await InitializeAsync(directory, startup, args, stopping.Token).ConfigureAwait(false);
                    previous = startup;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), stopping.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            await Console.Error.WriteLineAsync($"Initialization supervisor could not access the startup files or run initialize ({ex.GetType().Name}).").ConfigureAwait(false);
            return 1;
        }

        void Stop(PosixSignalContext context)
        {
            context.Cancel = true;
            stopping.Cancel();
        }
    }

    private static async Task<string?> ReadStartupIdAsync(string directory, CancellationToken cancellationToken)
    {
        try
        {
            var id = await File.ReadAllTextAsync(Path.Combine(directory, StartupMarker.StartupFile), cancellationToken).ConfigureAwait(false);
            return Guid.TryParseExact(id, "N", out _) ? id : throw new IOException("The announced startup ID is invalid.");
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private static async Task InitializeAsync(string directory, string startupId, string[] args, CancellationToken cancellationToken)
    {
        var failure = Path.Combine(directory, $"{startupId}.{Guid.NewGuid():N}.failure");
        var start = new ProcessStartInfo(Environment.ProcessPath!);
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        }

        start.ArgumentList.Add("initialize");
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment[StartupMarker.FailureFileVariable] = failure;
        new StartupMarker(startupId, StartupMarker.Running, null, DateTimeOffset.UtcNow).WriteTo(directory);
        try
        {
            using var child = Process.Start(start) ?? throw new IOException("Unable to start initialize.");
            try
            {
                await child.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (!child.HasExited)
                {
                    child.Kill(entireProcessTree: true);
                    await child.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                }

                throw;
            }

            var step = child.ExitCode != 0 && File.Exists(failure)
                ? await File.ReadAllTextAsync(failure, cancellationToken).ConfigureAwait(false)
                : null;
            var state = child.ExitCode == 0 ? StartupMarker.Succeeded : InitializeCommand.IsStep(step) ? StartupMarker.Failed : StartupMarker.Exited;
            new StartupMarker(startupId, state, state == StartupMarker.Failed ? step : null, DateTimeOffset.UtcNow).WriteTo(directory);
            await Console.Out.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(new
            {
                message = "Initialization process exited",
                startupId,
                state,
                exitCode = child.ExitCode,
            })).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(failure);
        }
    }
}
