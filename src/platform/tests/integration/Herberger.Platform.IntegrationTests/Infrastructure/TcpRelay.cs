using System.Net;
using System.Net.Sockets;

namespace Herberger.Platform.IntegrationTests.Infrastructure;

/// <summary>
/// A TCP relay in front of a dependency. Tests point the Platform at it to cut the dependency off mid-test and to
/// count how many bytes the dependency actually sent.
/// </summary>
public sealed class TcpRelay : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Uri _target;
    private readonly CancellationTokenSource _stopping = new();
    private readonly List<TcpClient> _connections = [];
    private readonly Task _accepting;
    private long _downstreamBytes;
    private volatile bool _rejectNewConnections;
    private TransferGate? _nextTransferGate;

    public TcpRelay(Uri target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _target = target;
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public Uri Endpoint => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");

    /// <summary>Bytes sent from the dependency back to the Platform.</summary>
    public long DownstreamBytes => Interlocked.Read(ref _downstreamBytes);

    /// <summary>Pauses the next downstream transfer after forwarding exactly this many bytes.</summary>
    public TransferGate GateNextTransfer(int bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        var gate = new TransferGate(bytes);
        if (Interlocked.CompareExchange(ref _nextTransferGate, gate, null) is not null)
        {
            throw new InvalidOperationException("A transfer gate is already armed.");
        }

        return gate;
    }

    /// <summary>Temporarily interrupts new connections without changing the address of the dependency.</summary>
    public bool RejectNewConnections
    {
        get => _rejectNewConnections;
        set => _rejectNewConnections = value;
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
            if (RejectNewConnections)
            {
                inbound.Dispose();
                continue;
            }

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
        TransferGate? gate = null;
        try
        {
            await outbound.ConnectAsync(_target.Host, _target.Port, connection.Token);
            var up = PumpAsync(inbound.GetStream(), outbound.GetStream(), countDownstream: false, connection.Token);
            var down = PumpAsync(outbound.GetStream(), inbound.GetStream(), countDownstream: true, connection.Token,
                () => gate = Interlocked.Exchange(ref _nextTransferGate, null));
            var finished = await Task.WhenAny(up, down);
            await connection.CancelAsync();
            await Task.WhenAll(up, down);
            if (finished == up && !_stopping.IsCancellationRequested)
            {
                outbound.Dispose();
                gate?.Disconnected.TrySetResult();
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            inbound.Dispose();
            outbound.Dispose();
        }
    }

    private async Task PumpAsync(Stream from, Stream to, bool countDownstream, CancellationToken token, Func<TransferGate?>? claimGate = null)
    {
        var buffer = new byte[64 * 1024];
        TransferGate? gate = null;
        var remaining = 0;
        try
        {
            int read;
            while ((read = await from.ReadAsync(buffer.AsMemory(0, gate is null ? buffer.Length : Math.Min(buffer.Length, remaining)), token)) > 0)
            {
                if (gate is null && claimGate?.Invoke() is { } armed)
                {
                    gate = armed;
                    remaining = gate.Bytes;
                }

                var forward = gate is null ? read : Math.Min(read, remaining);
                await to.WriteAsync(buffer.AsMemory(0, forward), token);
                if (countDownstream)
                {
                    Interlocked.Add(ref _downstreamBytes, forward);
                }

                if (gate is not null && (remaining -= forward) == 0)
                {
                    gate.Reached.TrySetResult();
                    await gate.Released.Task.WaitAsync(token);
                    gate = null;
                    if (forward < read)
                    {
                        await to.WriteAsync(buffer.AsMemory(forward, read - forward), token);
                        Interlocked.Add(ref _downstreamBytes, read - forward);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public sealed class TransferGate
    {
        internal TransferGate(int bytes) => Bytes = bytes;

        internal int Bytes { get; }

        internal TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Disconnected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Paused => Reached.Task;

        public Task UpstreamDisconnected => Disconnected.Task;

        public void Release() => Released.TrySetResult();
    }
}
