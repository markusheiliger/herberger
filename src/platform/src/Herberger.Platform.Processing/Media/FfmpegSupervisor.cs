using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Herberger.Platform.Domain.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Herberger.Platform.Processing.Media;

/// <summary>The media tool exceeded its execution budget without reporting a source read failure.</summary>
public sealed class MediaProcessTimeoutException(string message) : TimeoutException(message);

/// <summary>The result of one FFmpeg or ffprobe run.</summary>
public sealed record ProcessOutcome(
    int ExitCode, string StandardOutput, string StandardError, bool TimedOut, bool OutputTruncated, bool SourceReadFailed)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut;

    internal void EnsureSourceReadCompleted(string tool)
    {
        if (SourceReadFailed)
        {
            throw new IOException($"{tool} could not read the source video from the object store.");
        }

        if (TimedOut)
        {
            throw new MediaProcessTimeoutException($"{tool} timed out before it could finish processing the source video.");
        }
    }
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
    public const int MaxCapturedOutputLength = 256 * 1024;
    public const int MaxCapturedErrorLength = 4000;
    private const int ProtocolPrefixLength = 256;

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
        var output = DrainAsync(process.StandardOutput, MaxCapturedOutputLength, scanForSourceFailure: false);
        var error = DrainAsync(process.StandardError, MaxCapturedErrorLength, scanForSourceFailure: true);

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
            timedOut = true;
        }

        var stdout = await output.ConfigureAwait(false);
        var stderr = await error.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var outcome = new ProcessOutcome(process.ExitCode, stdout.Text, stderr.Text, timedOut, stdout.Truncated, stderr.SourceReadFailed);
        if (!outcome.Succeeded || outcome.SourceReadFailed)
        {
            LogFailed(_logger, tool, process.ExitCode, timedOut, stderr.Text);
        }

        return outcome;
    }

    private static async Task<Capture> DrainAsync(StreamReader stream, int limit, bool scanForSourceFailure)
    {
        var captured = new StringBuilder();
        var buffer = new char[4096];
        var prefix = scanForSourceFailure ? new char[ProtocolPrefixLength] : [];
        var prefixLength = 0;
        var found = false;
        var truncated = false;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
        {
            var retained = Math.Min(read, limit - captured.Length);
            captured.Append(buffer, 0, retained);
            truncated |= retained < read;
            if (scanForSourceFailure && !found)
            {
                found = ScanProtocolPrefixes(buffer.AsSpan(0, read), prefix, ref prefixLength);
            }
        }

        return new Capture(captured.ToString(), truncated, found || (scanForSourceFailure && SourceProtocolFailure().IsMatch(prefix.AsSpan(0, prefixLength))));
    }

    // FFmpeg can exit successfully despite a failed read. Check the protocol prefix of every
    // diagnostic line, even when the line or the accumulated output exceeds the capture limit.
    private static bool ScanProtocolPrefixes(ReadOnlySpan<char> chunk, Span<char> prefix, ref int length)
    {
        while (!chunk.IsEmpty)
        {
            var newline = chunk.IndexOf('\n');
            var line = newline < 0 ? chunk : chunk[..newline];
            var take = Math.Min(line.Length, prefix.Length - length);
            line[..take].CopyTo(prefix[length..]);
            length += take;
            if (newline < 0)
            {
                break;
            }

            if (SourceProtocolFailure().IsMatch(prefix[..length]))
            {
                return true;
            }

            length = 0;
            chunk = chunk[(newline + 1)..];
        }

        return false;
    }

    [GeneratedRegex(@"^\[(?:https?|httpproxy|tcp|tls) @ [^\]\r\n]+\] (?:\[error\]|\[warning\] HTTP error )")]
    private static partial Regex SourceProtocolFailure();

    private sealed record Capture(string Text, bool Truncated, bool SourceReadFailed);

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

    public void Dispose() => _slots.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Herberger:Media:MaxConcurrentProcesses is {ConfiguredLimit}, outside the supported range; using {ProcessLimit}")]
    private static partial void LogAdjustedConcurrency(ILogger logger, int configuredLimit, int processLimit);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Tool} exited with {ExitCode} (timed out: {TimedOut}): {Error}")]
    private static partial void LogFailed(ILogger logger, string tool, int exitCode, bool timedOut, string error);
}
