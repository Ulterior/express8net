// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;

namespace KiwiSdrSkimmer;

/// <summary>A WebSocket connection that works in the background. All members are for one thread.</summary>
internal sealed class Connection
{
    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _end = new();
    private readonly BlockingCollection<byte[]> _received = [];
    private readonly Channel<string> _commands = Channel.CreateUnbounded<string>();
    private readonly Task _work;
    private volatile bool _open;

    public Connection(Uri address)
    {
        _socket.Options.KeepAliveInterval = TimeSpan.Zero;    // the receiver has its own way, see KiwiSource
        _socket.Options.CollectHttpResponseDetails = true;
        _work = Task.Run(() => WorkAsync(address));
    }

    public bool IsOpen => _open;
    /// <summary>It has ended, and all that was received is read.</summary>
    public bool IsClosed => _work.IsCompleted && _received.Count == 0;
    /// <summary>Why it has ended.</summary>
    public string Reason { get; private set; } = "";
    /// <summary>The name of the receiver is not known on the internet.</summary>
    public bool UnknownHost { get; private set; }
    /// <summary>The address the server names instead, or null.</summary>
    public string? Location { get; private set; }

    /// <summary>The next message, or null if none comes within ms.</summary>
    public byte[]? Receive(int ms) => _received.TryTake(out byte[]? message, ms) ? message : null;

    public void Send(string text) => _commands.Writer.TryWrite(text);

    /// <summary>Closes the connection, at most CloseMs later. Nothing has to wait for the task.</summary>
    public async Task CloseAsync()
    {
        try
        {
            if (_open) await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, new CancellationTokenSource(CloseMs).Token);
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException or InvalidOperationException) { /* it is closed already */ }
        _open = false;
        await _end.CancelAsync();
        await _work;
        _socket.Dispose();
    }

    private async Task WorkAsync(Uri address)
    {
        try
        {
            await _socket.ConnectAsync(address, _end.Token);
            _open = true;
            Task sending = SendAsync();
            await ReceiveAsync();
            Reason = "it closed the connection";
            _commands.Writer.TryComplete();
            await sending;
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException or InvalidOperationException or IOException) { Explain(error); }
        _open = false;
    }

    private async Task SendAsync()
    {
        await foreach (string text in _commands.Reader.ReadAllAsync(_end.Token))
            await _socket.SendAsync(Encoding.Latin1.GetBytes(text), WebSocketMessageType.Text, true, _end.Token);
    }

    private async Task ReceiveAsync()
    {
        var part = new byte[1 << 16];
        var message = new MemoryStream();
        while (true)
        {
            WebSocketReceiveResult result = await _socket.ReceiveAsync(part, _end.Token);
            if (result.MessageType == WebSocketMessageType.Close) return;
            message.Write(part, 0, result.Count);
            if (message.Length > MessageMax) throw new IOException("it sent a message that is too long");
            if (!result.EndOfMessage) continue;
            _received.Add(message.ToArray());
            message.SetLength(0);
        }
    }

    private void Explain(Exception error)
    {
        int status = (int)_socket.HttpStatusCode;
        if (status is >= 300 and < 400 && _socket.HttpResponseHeaders is { } headers)
            Location = headers.FirstOrDefault(h => h.Key.Equals("Location", StringComparison.OrdinalIgnoreCase)).Value?.FirstOrDefault();
        for (Exception? e = error; e is not null; e = e.InnerException) if (e is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData }) UnknownHost = true;
        Reason = UnknownHost ? "the address is unknown" : _open ? "the connection was lost" : status > 0 ? $"it is no KiwiSDR, or not one for programs (HTTP {status})"
            : (error.GetBaseException() as SocketException)?.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => "it refused the connection",
                SocketError.HostUnreachable or SocketError.NetworkUnreachable => "there is no way to it",
                SocketError.TimedOut => "no answer",
                _ => error.GetBaseException().Message
            };
    }
}
