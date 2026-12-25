using System.Diagnostics;
using System.Text;
using Herberger.Platform.Domain.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Processing.Media;

/// <summary>The result of one FFmpeg or ffprobe run.</summary>
public sealed record ProcessOutcome(int ExitCode, string StandardOutput, string StandardError, bool TimedOut)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut;
}

/// <summary>
/// Runs up to two <c>ffmpeg</c> and <c>ffprobe</c> processes at once (research R10), each with a timeout,
/// its exit code and its error output captured. A cancelled or timed-out
/// process is killed with its children.
/// </summary>
public sealed partial class FfmpegSupervisor : IDisposable
{
    public const string Ffmpeg = "ffmpeg";
    public const string Ffprobe = "ffprobe";
    private const int MaxConcurrentProcesses = 2;
    private const int MaxCapturedErrorLength = 4000;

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
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            timedOut = true;
        }

        var stdout = await output.ConfigureAwait(false);
        var stderr = Truncate(await error.ConfigureAwait(false));
        var outcome = new ProcessOutcome(process.ExitCode, stdout, stderr, timedOut);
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

    private static string Truncate(string text) =>
        text.Length <= MaxCapturedErrorLength ? text : new StringBuilder(text, 0, MaxCapturedErrorLength, MaxCapturedErrorLength + 1).Append('…').ToString();

    public void Dispose() => _slots.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Tool} exited with {ExitCode} (timed out: {TimedOut})")]
    private static partial void LogFailed(ILogger logger, string tool, int exitCode, bool timedOut);
}
