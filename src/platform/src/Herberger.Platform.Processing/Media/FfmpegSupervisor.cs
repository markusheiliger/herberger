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

    internal bool SourceReadFailed { get; init; }

    internal bool ScratchWriteFailed { get; init; }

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
    private readonly IHttpClientFactory? _clients;
    private int _running;
    private int _maxObserved;

    public FfmpegSupervisor(IOptions<MediaLimits> limits, ILogger<FfmpegSupervisor> logger, IHttpClientFactory? clients = null)
    {
        ArgumentNullException.ThrowIfNull(limits);
        _slots = new SemaphoreSlim(Math.Clamp(limits.Value.MaxConcurrentProcesses, 1, MaxConcurrentProcesses));
        _timeout = TimeSpan.FromSeconds(limits.Value.ProcessTimeoutSeconds);
        _logger = logger;
        _clients = clients;
    }

    /// <summary>The most processes that ran at the same time since start, for tests and diagnostics.</summary>
    public int MaxObservedConcurrency => Volatile.Read(ref _maxObserved);

    public async Task<ProcessOutcome> RunAsync(
        string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken, string? sourceUrl = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        var running = Interlocked.Increment(ref _running);
        UpdateMax(running);
        try
        {
            if (sourceUrl is null)
            {
                return await RunProcessAsync(tool, arguments, cancellationToken).ConfigureAwait(false);
            }

            var source = new MediaSourceRead(sourceUrl,
                _clients ?? throw new InvalidOperationException("No HTTP client factory is available for the media source."));
            return await source.RunAsync(
                url => RunProcessAsync(tool, arguments.Select(arg => arg == sourceUrl ? url : arg), cancellationToken, source),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _running);
            _slots.Release();
        }
    }

    private async Task<ProcessOutcome> RunProcessAsync(
        string tool, IEnumerable<string> arguments, CancellationToken cancellationToken, MediaSourceRead? source = null)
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
        var diagnostics = new DiagnosticScan();
        var error = DrainAsync(process.StandardError, MaxCapturedErrorLength, timeout.Token, diagnostics);
        var timedOut = false;
        var sourceReadPendingAtTimeout = false;
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(timeout.Token), output, error).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            sourceReadPendingAtTimeout = source?.HasPendingRead == true;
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
            SourceReadFailed = diagnostics.SourceReadFailed || sourceReadPendingAtTimeout || source?.Failed == true,
            ScratchWriteFailed = diagnostics.ScratchWriteFailed,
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

    private static async Task<(string Text, bool Truncated)> DrainAsync(
        StreamReader reader, int limit, CancellationToken cancellationToken, DiagnosticScan? diagnostics = null)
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
                diagnostics?.Append(buffer.AsSpan(0, read));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Keep transport diagnostics already captured when the process timed out.
        }

        diagnostics?.EndLine();
        return (captured.ToString(), truncated);
    }

    private sealed class DiagnosticScan
    {
        private const string RangeNotSatisfiable = "HTTP error 416";
        private readonly char[] _prefix = new char[64];
        private readonly char[] _tail = new char[64];
        private int _prefixLength;
        private int _tailLength;
        private bool _rangeNotSatisfiable;

        public bool SourceReadFailed { get; private set; }

        public bool ScratchWriteFailed { get; private set; }

        public void Append(ReadOnlySpan<char> text)
        {
            int newline;
            while ((newline = text.IndexOf('\n')) >= 0)
            {
                AppendLinePart(text[..newline]);
                EndLine();
                text = text[(newline + 1)..];
            }

            AppendLinePart(text);
        }

        public void EndLine()
        {
            var prefix = _prefix.AsSpan(0, _prefixLength);
            var tail = ((ReadOnlySpan<char>)_tail.AsSpan(0, _tailLength)).TrimEnd('\r');
            SourceReadFailed |= MediaSourceRead.IsTransportError(prefix, tail, _rangeNotSatisfiable);
            ScratchWriteFailed |= MediaPreparer.IsScratchWriteError(prefix, tail);
            _prefixLength = _tailLength = 0;
            _rangeNotSatisfiable = false;
        }

        private void AppendLinePart(ReadOnlySpan<char> part)
        {
            if (part.IsEmpty)
            {
                return;
            }

            // Diagnostics use a line prefix and suffix, even when a URL makes the line arbitrarily long.
            var prefixCount = Math.Min(part.Length, _prefix.Length - _prefixLength);
            part[..prefixCount].CopyTo(_prefix.AsSpan(_prefixLength));
            _prefixLength += prefixCount;
            if (!_rangeNotSatisfiable)
            {
                Span<char> boundary = stackalloc char[2 * (RangeNotSatisfiable.Length - 1)];
                var left = Math.Min(_tailLength, RangeNotSatisfiable.Length - 1);
                var right = Math.Min(part.Length, RangeNotSatisfiable.Length - 1);
                _tail.AsSpan(_tailLength - left, left).CopyTo(boundary);
                part[..right].CopyTo(boundary[left..]);
                _rangeNotSatisfiable = part.Contains(RangeNotSatisfiable, StringComparison.Ordinal)
                    || boundary[..(left + right)].Contains(RangeNotSatisfiable, StringComparison.Ordinal);
            }

            var incoming = Math.Min(part.Length, _tail.Length);
            var retained = Math.Min(_tailLength, _tail.Length - incoming);
            _tail.AsSpan(_tailLength - retained, retained).CopyTo(_tail);
            part[^incoming..].CopyTo(_tail.AsSpan(retained));
            _tailLength = retained + incoming;
        }
    }

    public void Dispose() => _slots.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Tool} exited with {ExitCode} (timed out: {TimedOut})")]
    private static partial void LogFailed(ILogger logger, string tool, int exitCode, bool timedOut);
}
