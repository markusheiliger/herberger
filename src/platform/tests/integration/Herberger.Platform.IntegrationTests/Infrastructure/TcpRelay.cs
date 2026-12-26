using System.Net;
using System.Net.Sockets;

namespace Herberger.Platform.IntegrationTests.Infrastructure;

/// <summary>
/// A TCP relay in front of a dependency. Tests can disconnect it or pause an in-flight response.
/// </summary>
public sealed class TcpRelay : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Uri _target;
    private readonly CancellationTokenSource _stopping = new();
    private readonly List<TcpClient> _connections = [];
    private readonly Task _accepting;
    private ResponsePause? _pause;

    public TcpRelay(Uri target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _target = target;
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public Uri Endpoint => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");

    /// <summary>Stops forwarding the first connection to send this many response bytes after arming.</summary>
    public ResponsePause PauseResponseAfter(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        var pause = new ResponsePause(bytes);
        return Interlocked.CompareExchange(ref _pause, pause, null) is null
            ? pause
            : throw new InvalidOperationException("A response pause is already armed.");
    }

    /// <summary>Closes every connection and refuses new ones, as if the dependency stopped.</summary>
    public async Task StopAsync()
    {
        await _stopping.CancelAsync();
        _listener.Stop();
        lock (_connections)
        {
            foreach (var connection in _connections)
            {
                connection.Dispose();
            }
        }

        try
        {
            await _accepting;
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_stopping.IsCancellationRequested)
        {
            await StopAsync();
        }

        _stopping.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            var inbound = await _listener.AcceptTcpClientAsync(_stopping.Token);
            var outbound = new TcpClient();
            lock (_connections)
            {
                _connections.Add(inbound);
                _connections.Add(outbound);
            }

            _ = RelayAsync(inbound, outbound);
        }
    }

    private async Task RelayAsync(TcpClient inbound, TcpClient outbound)
    {
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        var requestEnded = false;
        try
        {
            await outbound.ConnectAsync(_target.Host, _target.Port, connection.Token);
            var up = PumpAsync(inbound.GetStream(), outbound.GetStream(), connection.Token);
            var down = PumpAsync(outbound.GetStream(), inbound.GetStream(), connection.Token, inbound);
            requestEnded = await Task.WhenAny(up, down) == up && !connection.IsCancellationRequested;
            await connection.CancelAsync();
            await Task.WhenAll(up, down);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            inbound.Dispose();
            outbound.Dispose();
            if (requestEnded)
            {
                Volatile.Read(ref _pause)?.RequestClosed(inbound);
            }
        }
    }

    private async Task PumpAsync(Stream from, Stream to, CancellationToken cancellationToken, TcpClient? downstream = null)
    {
        var buffer = new byte[64 * 1024];
        long forwarded = 0;
        try
        {
            int read;
            while ((read = await from.ReadAsync(buffer, cancellationToken)) > 0)
            {
                var pause = downstream is null ? null : Volatile.Read(ref _pause);
                if (pause is not null && forwarded < pause.Bytes && forwarded + read >= pause.Bytes)
                {
                    var prefix = (int)(pause.Bytes - forwarded);
                    await to.WriteAsync(buffer.AsMemory(0, prefix), cancellationToken);
                    if (pause.TryPause(downstream!))
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                        return;
                    }

                    await to.WriteAsync(buffer.AsMemory(prefix, read - prefix), cancellationToken);
                }
                else
                {
                    await to.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }

                if (pause is not null)
                {
                    forwarded += read;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public sealed class ResponsePause
    {
        private readonly TaskCompletionSource<TcpClient> _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<long> _terminated = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal ResponsePause(long bytes) => Bytes = bytes;

        internal long Bytes { get; }

        public Task Paused => _paused.Task;

        public Task<long> Terminated => _terminated.Task;

        internal bool TryPause(TcpClient connection) => _paused.TrySetResult(connection);

        internal void RequestClosed(TcpClient connection)
        {
            if (_paused.Task.IsCompletedSuccessfully && ReferenceEquals(_paused.Task.Result, connection))
            {
                _terminated.TrySetResult(Bytes);
            }
        }
    }
}
