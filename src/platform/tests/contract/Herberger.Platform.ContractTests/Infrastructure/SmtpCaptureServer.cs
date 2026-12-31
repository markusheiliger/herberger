using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using MimeKit;
using SmtpServer;
using SmtpServer.Protocol;
using SmtpServer.Storage;

namespace Herberger.Platform.ContractTests.Infrastructure;

public enum SmtpCaptureMode
{
    Accept,
    Refuse,
    DropBeforeAcknowledging,
}

/// <summary>
/// An in-process SMTP sink that captures every message. <see cref="UnreachablePort"/> gives a port where no
/// relay listens, to simulate an unreachable relay.
/// </summary>
public sealed class SmtpCaptureServer : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly SmtpServer.SmtpServer _server;
    private readonly Task _running;
    private readonly CaptureStore _store;

    public SmtpCaptureServer(SmtpCaptureMode mode = SmtpCaptureMode.Accept)
    {
        _store = new CaptureStore(mode);
        Port = FreePort();
        var options = new SmtpServerOptionsBuilder().ServerName("localhost").Port(Port).Build();
        var services = new SmtpServer.ComponentModel.ServiceProvider();
        services.Add(_store);
        _server = new SmtpServer.SmtpServer(options, services);
        _running = _server.StartAsync(_stop.Token);
    }

    public int Port { get; }

    public IReadOnlyCollection<MimeMessage> Messages => _store.Messages;

    /// <summary>A port with nothing listening on it.</summary>
    public static int UnreachablePort() => FreePort();

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _server.Shutdown();
        try
        {
            await _running;
        }
        catch (OperationCanceledException)
        {
        }

        _stop.Dispose();
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class CaptureStore(SmtpCaptureMode mode) : MessageStore
    {
        private readonly ConcurrentQueue<MimeMessage> _messages = new();

        public IReadOnlyCollection<MimeMessage> Messages => _messages.ToArray();

        public override async Task<SmtpResponse> SaveAsync(
            ISessionContext context, IMessageTransaction transaction, ReadOnlySequence<byte> buffer, CancellationToken cancellationToken)
        {
            if (mode == SmtpCaptureMode.Refuse)
            {
                return new SmtpResponse(SmtpReplyCode.TransactionFailed, "Test relay refused the message");
            }

            await using var stream = new MemoryStream(buffer.ToArray());
            _messages.Enqueue(await MimeMessage.LoadAsync(stream, cancellationToken));
            if (mode == SmtpCaptureMode.DropBeforeAcknowledging)
            {
                context.Pipe.Dispose();
            }

            return SmtpResponse.Ok;
        }
    }
}
