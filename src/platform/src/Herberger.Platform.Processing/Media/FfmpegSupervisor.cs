using System.Diagnostics;
using System.Text;
using Herberger.Platform.Domain.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Processing.Media;

/// <summary>The result of one FFmpeg or ffprobe run.</summary>
public sealed record ProcessOutcome(int ExitCode, string StandardOutput, string StandardError, bool TimedOut)
{
    public bool StandardOutputTruncated { get; init; }

    public bool StandardErrorTruncated { get; init; }

    public bool Succeeded => ExitCode == 0 && !TimedOut;
}

/// <summary>
/// Runs up to two <c>ffmpeg</c> and <c>ffprobe</c> processes at once (research R10), each with a timeout,
/// its exit code and its error output captured. A cancelled or timed-out
/// process is killed with its children.
/// </summary>
public sealed partial class FfmpegSupervisor : IMediaProcessRunner, IDisposable
{
    public const string Ffmpeg = "ffmpeg";
    public const string Ffprobe = "ffprobe";
    public const int MaxCapturedOutputLength = 256 * 1024;
    public const int MaxCapturedErrorLength = 4000;
    private const int MaxConcurrentProcesses = 2;

    private readonly SemaphoreSlim _slots;
    private readonly TimeSpan _timeout;
    private readonly ILogger<FfmpegSupervisor> _logger;
    private int _running;
    private int _maxObserved;

    public FfmpegSupervisor(IOptions<MediaLimits> limits, ILogger<FfmpegSupervisor> logger)
    {
        ArgumentNullException.ThrowIfNull(limits);
        _slots = new SemaphoreSlim(Math.Clamp(limits.Value.MaxConcurrentProcesses, 1, MaxConcurrentProcesses));
        _timeout = TimeSpan.FromSeconds(limits.Value.ProcessTimeoutSeconds);
        _logger = logger;
    }

    /// <summary>The most processes that ran at the same time since start, for tests and diagnostics.</summary>
    public int MaxObservedConcurrency => Volatile.Read(ref _maxObserved);

    public async Task<ProcessOutcome> RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        var running = Interlocked.Increment(ref _running);
        UpdateMax(running);
        try
        {
            return await RunProcessAsync(tool, arguments, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _running);
            _slots.Release();
        }
    }

    private async Task<ProcessOutcome> RunProcessAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(tool)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };
        process.Start();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        var output = DrainAsync(process.StandardOutput, MaxCapturedOutputLength, timeout.Token);
        var error = DrainAsync(process.StandardError, MaxCapturedErrorLength, timeout.Token);
        var timedOut = false;
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(timeout.Token), output, error).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The process exited between the check and Kill.
            }

            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            timedOut = true;
        }

        var stdout = output.IsCompletedSuccessfully ? await output.ConfigureAwait(false) : default;
        var stderr = error.IsCompletedSuccessfully ? await error.ConfigureAwait(false) : default;
        var outcome = new ProcessOutcome(process.ExitCode, stdout.Text ?? string.Empty, stderr.Text ?? string.Empty, timedOut)
        {
            StandardOutputTruncated = stdout.Truncated,
            StandardErrorTruncated = stderr.Truncated,
        };
        if (!outcome.Succeeded)
        {
            // Tool stderr can contain presigned input URLs and arbitrary text from untrusted media.
            LogFailed(_logger, tool, process.ExitCode, timedOut);
        }

        return outcome;
    }

    private void UpdateMax(int running)
    {
        int observed;
        do
        {
            observed = Volatile.Read(ref _maxObserved);
            if (running <= observed)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref _maxObserved, running, observed) != observed);
    }

    private static async Task<(string Text, bool Truncated)> DrainAsync(StreamReader reader, int limit, CancellationToken cancellationToken)
    {
        var captured = new StringBuilder();
        var buffer = new char[4096];
        var truncated = false;
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
            {
                var retain = Math.Min(read, limit - captured.Length);
                captured.Append(buffer, 0, retain);
                truncated |= retain < read;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Keep transport diagnostics already captured when the process timed out.
        }

        return (captured.ToString(), truncated);
    }

    public void Dispose() => _slots.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Tool} exited with {ExitCode} (timed out: {TimedOut})")]
    private static partial void LogFailed(ILogger logger, string tool, int exitCode, bool timedOut);
}
