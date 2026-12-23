using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Herberger.Platform.Domain.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Processing.Media;

/// <summary>The result of one FFmpeg or ffprobe run.</summary>
public sealed partial record ProcessOutcome(int ExitCode, string StandardOutput, string StandardError, bool TimedOut)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut;

    internal void EnsureSourceReadCompleted(string tool)
    {
        if (TimedOut)
        {
            throw new TimeoutException($"{tool} timed out before it could finish processing the source video.");
        }

        if (SourceProtocolFailure().IsMatch(StandardError))
        {
            throw new IOException($"{tool} could not read the source video from the object store.");
        }
    }

    // FFmpeg can log a failed read even when the process exits successfully. Use the protocol
    // context rather than the process exit code or diagnostics from the demuxer.
    [GeneratedRegex(@"^\[(?:https?|httpproxy|tcp|tls) @ [^\]\r\n]+\] (?:\[error\]|\[warning\] HTTP error )", RegexOptions.Multiline)]
    private static partial Regex SourceProtocolFailure();
}

/// <summary>
/// Runs <c>ffmpeg</c> and <c>ffprobe</c> from .NET (research R10) under a shared concurrency limit of at most
/// <see cref="MediaLimits.ProcessConcurrencyCeiling"/>. Each process runs with a timeout and has its exit code and
/// error output captured. A cancelled or timed-out process is killed with its children.
/// </summary>
public sealed partial class FfmpegSupervisor : IDisposable
{
    public const string Ffmpeg = "ffmpeg";
    public const string Ffprobe = "ffprobe";
    internal const string SourceReadLogLevel = "level+warning";
    private const int MaxCapturedErrorLength = 4000;

    private readonly SemaphoreSlim _slots;
    private readonly TimeSpan _timeout;
    private readonly ILogger<FfmpegSupervisor> _logger;
    private int _running;
    private int _maxObserved;

    public FfmpegSupervisor(IOptions<MediaLimits> limits, ILogger<FfmpegSupervisor> logger)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var configuredLimit = limits.Value.MaxConcurrentProcesses;
        var processLimit = Math.Clamp(configuredLimit, 1, MediaLimits.ProcessConcurrencyCeiling);
        if (configuredLimit != processLimit)
        {
            LogAdjustedConcurrency(logger, configuredLimit, processLimit);
        }

        _slots = new SemaphoreSlim(processLimit, processLimit);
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
        var stderr = await error.ConfigureAwait(false);
        var outcome = new ProcessOutcome(process.ExitCode, stdout, stderr, timedOut);
        if (!outcome.Succeeded)
        {
            LogFailed(_logger, tool, process.ExitCode, timedOut, Truncate(stderr));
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Herberger:Media:MaxConcurrentProcesses is {ConfiguredLimit}, outside the supported range; using {ProcessLimit}")]
    private static partial void LogAdjustedConcurrency(ILogger logger, int configuredLimit, int processLimit);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Tool} exited with {ExitCode} (timed out: {TimedOut}): {Error}")]
    private static partial void LogFailed(ILogger logger, string tool, int exitCode, bool timedOut, string error);
}
