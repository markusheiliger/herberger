using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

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
    private readonly Channel<long> _terminated = Channel.CreateUnbounded<long>();
    private long _downstreamBytes;
    private volatile bool _stallRequests;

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

    /// <summary>Keep the connection open but withhold requests until the relay is stopped.</summary>
    public void StallRequests() => _stallRequests = true;

    /// <summary>Waits for a connection that transferred at least the specified response bytes to close upstream.</summary>
    public async Task WaitForUpstreamTerminationAsync(long minimumBytes, CancellationToken cancellationToken)
    {
        while (await _terminated.Reader.ReadAsync(cancellationToken) < minimumBytes)
        {
        }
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
        Task<long>? up = null;
        Task<long>? down = null;
        try
        {
            await outbound.ConnectAsync(_target.Host, _target.Port, _stopping.Token);
            up = PumpAsync(inbound.GetStream(), outbound.GetStream(), countDownstream: false);
            down = PumpAsync(outbound.GetStream(), inbound.GetStream(), countDownstream: true);
            await Task.WhenAny(up, down);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            inbound.Dispose();
            outbound.Dispose();
            if (up is not null)
            {
                await up;
            }

            if (down is not null)
            {
                _terminated.Writer.TryWrite(await down);
            }
        }
    }

    private async Task<long> PumpAsync(Stream from, Stream to, bool countDownstream)
    {
        var buffer = new byte[64 * 1024];
        long transferred = 0;
        try
        {
            int read;
            while ((read = await from.ReadAsync(buffer, _stopping.Token)) > 0)
            {
                if (!countDownstream && _stallRequests)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, _stopping.Token);
                }

                await to.WriteAsync(buffer.AsMemory(0, read), _stopping.Token);
                if (countDownstream)
                {
                    Interlocked.Add(ref _downstreamBytes, read);
                    transferred += read;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }

        return transferred;
    }
}
