using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace Toesig.Agent.Tests;

/// <summary>
/// A relay inside the test, under the reserved name, for the heartbeat and the link (ADR-0080): it greets each connection with the
/// greeting it is given (or with none), hands the test each message the agent sends, answers each as the test says, and keeps how
/// the agent closed. A connection can also be closed by the relay as soon as the agent's hello arrives.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class TestRelay : IDisposable
{
    private bool _readsNothing;
    private readonly BlockingCollection<string> _heard = [];
    private readonly BlockingCollection<byte[]> _frames = [];
    private readonly SemaphoreSlim _sending = new(1, 1);
    private WebSocket? _socket;
    private readonly TestHttpsServer _server;
    private readonly Lock _gate = new();
    private (int? Status, string? Reason)? _closed;

    /// <param name="answer">Given each message the agent sends, the text the relay sends back, or null for none.</param>
    /// <param name="closeAfter">Given each message the agent sends, whether the relay closes the connection (1000) once it has answered it.</param>
    /// <param name="holdAfterClose">Whether the relay, once it has read the agent's close, never answers it and holds the connection
    /// open for twenty seconds, as a relay that has gone would.</param>
    public TestRelay(TestAuthority authority, string? greeting, Func<string, string?>? answer = null, Func<string, bool>? closeAfter = null, bool holdAfterClose = false)
    {
        _server = new TestHttpsServer(authority.Server, _ => new ServedAnswer(101), webSocket: async (socket, _) =>
        {
            Volatile.Write(ref _socket, socket);
            if (greeting is not null)
            {
                await Send(socket, greeting);
            }

            while (await Receive(socket, TimeSpan.FromSeconds(60), _frames, () => ReadsNothing) is { } text)
            {
                // Answered before it is handed to the test, so a test that has seen a message knows its answer is on its way.
                if (answer?.Invoke(text) is { } reply)
                {
                    await _sending.WaitAsync();
                    try
                    {
                        await Send(socket, reply);
                    }
                    finally
                    {
                        _sending.Release();
                    }
                }

                _heard.Add(text);
                if (closeAfter?.Invoke(text) == true)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "goodbye", CancellationToken.None);
                    return;
                }
            }

            lock (_gate)
            {
                _closed = ((int?)socket.CloseStatus, socket.CloseStatusDescription);
            }

            if (holdAfterClose)
            {
                await Task.Delay(TimeSpan.FromSeconds(20));
            }
        });
    }

    public Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> Connect => _server.Connect;

    public int Connections => _server.Connections;

    /// <summary>While true the relay reads nothing, as one does that is stuck or means to be: what the agent sends waits in its turn.</summary>
    public bool ReadsNothing { get => Volatile.Read(ref _readsNothing); set => Volatile.Write(ref _readsNothing, value); }

    /// <summary>The close the agent sent on the last connection that ended, once the relay has read it.</summary>
    public (int? Status, string? Reason)? Closed
    {
        get
        {
            lock (_gate)
            {
                return _closed;
            }
        }
    }

    /// <summary>The next message the agent sent, or null when none comes within the wait (five seconds unless given).</summary>
    public string? Next(TimeSpan? wait = null) => _heard.TryTake(out string? text, wait ?? TimeSpan.FromSeconds(5)) ? text : null;

    /// <summary>Sends <paramref name="text"/> to the agent now on the current connection, as a relay does when a proctor acts.</summary>
    public void Send(string text)
    {
        WebSocket socket = Volatile.Read(ref _socket) ?? throw new InvalidOperationException("no connection to send on");
        _sending.Wait();
        try
        {
            Send(socket, text).GetAwaiter().GetResult();
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>The next binary message (a frame in its envelope) the agent sent, or null when none comes within the wait.</summary>
    public byte[]? NextFrame(TimeSpan? wait = null) => _frames.TryTake(out byte[]? frame, wait ?? TimeSpan.FromSeconds(5)) ? frame : null;

    /// <summary>How many binary messages are waiting to be taken.</summary>
    public int FramesWaiting => _frames.Count;

    /// <summary>Waits in real time, ten seconds at most, for the agent's close to reach the relay.</summary>
    public (int? Status, string? Reason)? WaitClosed()
    {
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (Closed is null && waiting.Elapsed < TimeSpan.FromSeconds(10))
        {
            Thread.Sleep(10);
        }

        return Closed;
    }

    public void Dispose()
    {
        _server.Dispose();
        _heard.Dispose();
        _frames.Dispose();
        _sending.Dispose();
    }

    /// <summary>A greeting as the relay sends it, with the timings given as JSON numbers.</summary>
    public static string Greeting(string heartbeatSeconds, string graceSeconds, string nonce = "abcdefghijklmnop0123") =>
        "{\"type\":\"serverHello\",\"protocolVersion\":\"1.16\",\"nonce\":\"" + nonce + "\",\"serverTime\":\"2026-12-02T10:00:00Z\","
        + "\"heartbeatSeconds\":" + heartbeatSeconds + ",\"graceSeconds\":" + graceSeconds + ",\"updateAvailable\":false}";

    /// <summary>The relay's answer to a beat, as the real relay gives it once it has recorded presence: its acknowledgement, naming the beat.</summary>
    public static string? Acknowledge(string text)
    {
        try
        {
            using JsonDocument message = JsonDocument.Parse(text);
            JsonElement root = message.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String
                && type.GetString() == "heartbeat" && root.TryGetProperty("sequence", out JsonElement sequence) && sequence.TryGetInt64(out long number)
                ? "{\"type\":\"heartbeatAck\",\"sequence\":" + number.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"lock\":null}"
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Task Send(WebSocket socket, string text) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);

    // The next text message, or null when none comes in time or the socket closes; binary messages on the way are kept apart as frames.
    private static async Task<string?> Receive(WebSocket socket, TimeSpan wait, BlockingCollection<byte[]> frames, Func<bool>? stuck = null)
    {
        using var limit = new CancellationTokenSource(wait);
        byte[] chunk = new byte[16 * 1024];
        try
        {
            while (true)
            {
                var message = new MemoryStream();
                WebSocketReceiveResult received;
                do
                {
                    while (stuck?.Invoke() == true)
                    {
                        await Task.Delay(10, limit.Token);
                    }

                    received = await socket.ReceiveAsync(chunk, limit.Token);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        return null;
                    }

                    message.Write(chunk, 0, received.Count);
                }
                while (!received.EndOfMessage);
                if (received.MessageType == WebSocketMessageType.Binary)
                {
                    frames.Add(message.ToArray());
                    continue;
                }

                return Encoding.UTF8.GetString(message.ToArray());
            }
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException)
        {
            return null;
        }
    }
}
