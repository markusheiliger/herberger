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
    private bool _paused;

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

    public void Pause()
    {
        lock (_connections)
        {
            _paused = true;
            foreach (var connection in _connections)
            {
                connection.Dispose();
            }

            _connections.Clear();
        }
    }

    public void Resume()
    {
        lock (_connections)
        {
            _paused = false;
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
                if (_paused)
                {
                    inbound.Dispose();
                    outbound.Dispose();
                    continue;
                }

                _connections.Add(inbound);
                _connections.Add(outbound);
            }

            _ = RelayAsync(inbound, outbound);
        }
    }

    private async Task RelayAsync(TcpClient inbound, TcpClient outbound)
    {
        try
        {
            await outbound.ConnectAsync(_target.Host, _target.Port, _stopping.Token);
            var up = PumpAsync(inbound.GetStream(), outbound.GetStream(), countDownstream: false);
            var down = PumpAsync(outbound.GetStream(), inbound.GetStream(), countDownstream: true);
            await Task.WhenAny(up, down);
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

    private async Task PumpAsync(Stream from, Stream to, bool countDownstream)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            int read;
            while ((read = await from.ReadAsync(buffer, _stopping.Token)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, read), _stopping.Token);
                if (countDownstream)
                {
                    Interlocked.Add(ref _downstreamBytes, read);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }
}
