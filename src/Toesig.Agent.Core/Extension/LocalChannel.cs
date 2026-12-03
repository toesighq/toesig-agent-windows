using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace Toesig.Agent.Core.Extension;

/// <summary>
/// The local channel's framing (as the macOS agent's LocalFraming, ADR-0037): the browser's own native-messaging format, a 32-bit length
/// in the machine's order (little-endian on every Windows the agent runs on, x64 and Arm64) followed by UTF-8 JSON, used on both hops so the bridge copies bytes and never re-encodes them. The length is
/// checked before anything is allocated: at most 1 MiB, Chrome's own limit, so a peer announcing four gigabytes costs four bytes.
/// </summary>
public static class LocalFraming
{
    /// <summary>The largest frame either side reads (MAX_LOCAL_FRAME_BYTES in the protocol package).</summary>
    public const int MaximumFrameBytes = 1024 * 1024;

    /// <summary>The payload with its length in front.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaximumFrameBytes)
        {
            throw new ArgumentException($"a frame of {payload.Length} bytes is over the {MaximumFrameBytes} allowed", nameof(payload));
        }

        byte[] frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)payload.Length);
        payload.CopyTo(frame.AsSpan(4));
        return frame;
    }

    /// <summary>
    /// The next frame's payload, or null at a clean end of the stream; throws <see cref="InvalidDataException"/> for a frame over the
    /// limit, before its body is read, and for one that ends before its declared length.
    /// </summary>
    public static async Task<byte[]?> ReadAsync(Stream stream, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(stream);
        byte[] header = new byte[4];
        int got = await Fill(stream, header, cancel).ConfigureAwait(false);
        if (got == 0)
        {
            return null;
        }

        if (got < 4)
        {
            throw new InvalidDataException("the frame ended before its length was read");
        }

        uint length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length > MaximumFrameBytes)
        {
            throw new InvalidDataException($"a frame declares {length} bytes, over the {MaximumFrameBytes} allowed");
        }

        byte[] body = new byte[length];
        if (await Fill(stream, body, cancel).ConfigureAwait(false) < length)
        {
            throw new InvalidDataException("the frame ended before its declared length");
        }

        return body;
    }

    private static async Task<int> Fill(Stream stream, byte[] buffer, CancellationToken cancel)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int got = await stream.ReadAsync(buffer.AsMemory(read), cancel).ConfigureAwait(false);
            if (got == 0)
            {
                break;
            }

            read += got;
        }

        return read;
    }
}

/// <summary>
/// Who the process at the other end of a pipe runs as (W35-S14-AC2, NC-12, as W2-S1-AC9 on macOS): the user its token names, read through
/// the access Windows gives any user, or null when Windows will not say.
/// </summary>
[SupportedOSPlatform("windows")]
public static partial class PeerIdentity
{
    /// <summary>The Windows user this agent runs as.</summary>
    public static SecurityIdentifier Self
    {
        get
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return identity.User ?? throw new InvalidOperationException("this process has no user");
        }
    }

    /// <summary>The user the process <paramref name="pid"/> runs as, or null when it cannot be told.</summary>
    public static SecurityIdentifier? Of(int pid)
    {
        IntPtr process = OpenProcess(0x1000, false, (uint)pid);
        if (process == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            if (!OpenProcessToken(process, 0x0008, out IntPtr token))
            {
                return null;
            }

            try
            {
                using var identity = new WindowsIdentity(token);
                return identity.User;
            }
            catch (Exception error) when (error is ArgumentException or System.Security.SecurityException or UnauthorizedAccessException)
            {
                return null;
            }
            finally
            {
                _ = CloseHandle(token);
            }
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    /// <summary>The Windows session the client of <paramref name="pipe"/> runs in, or null when Windows will not say.</summary>
    public static int? SessionOf(NamedPipeServerStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        return GetNamedPipeClientSessionId(pipe.SafePipeHandle.DangerousGetHandle(), out uint session) ? (int)session : null;
    }

    /// <summary>The process at the client end of <paramref name="pipe"/>, or null when Windows will not say.</summary>
    public static int? ClientOf(NamedPipeServerStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        return GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint pid) && pid != 0 ? (int)pid : null;
    }

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(IntPtr pipe, out uint process);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientSessionId(IntPtr pipe, out uint session);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}

/// <summary>
/// The agent's end of the local channel to the browser extension (W35-S14-AC2, ADR-0037, as the macOS agent's ExtensionServer): a named
/// pipe for this Windows user alone, its access list naming only that user (PipeOptions.CurrentUserOnly), and every client asked who it
/// runs as and in which session when it connects: another user's process, another session's and one Windows will not identify are each
/// refused. Several clients at once, one for each browser running the extension, and the next instance always listening before a client
/// is served, so the name is never free for another user to take; a name taken anyway is tried again, with a pause that grows, and said.
/// Whatever one connection meets ends that connection only. Frames over the limit end the connection; what a frame says is the
/// receiver's to check, and this only carries it.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ExtensionPipe : IDisposable
{
    /// <summary>How many browsers may hold the channel at once.</summary>
    public const int MaximumClients = 8;

    /// <summary>How long a send may wait on a client that is not reading before that client is let go.</summary>
    public static readonly TimeSpan SendPatience = TimeSpan.FromSeconds(5);

    private readonly string _name;
    private readonly Func<int, SecurityIdentifier?> _identify;
    private readonly SecurityIdentifier _self;
    private readonly int _session;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private readonly List<Client> _clients = [];
    private Task? _running;
    private int _refused;
    private int _connections;
    private int _disposed;

    /// <param name="name">The pipe's name; <see cref="NameFor"/> gives this user's.</param>
    /// <param name="log">The agent's log, which names no value from a frame.</param>
    /// <param name="identify">Who a process runs as; Windows' answer when not given, replaced only by the tests.</param>
    public ExtensionPipe(string name, Action<string> log, Func<int, SecurityIdentifier?>? identify = null)
    {
        _name = name;
        _log = log;
        _identify = identify ?? PeerIdentity.Of;
        _self = PeerIdentity.Self;
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        _session = self.SessionId;
    }

    /// <summary>
    /// A frame from the extension, as it came, with the number of the connection it came on (one for each browser); a handler that
    /// throws ends only that connection, and is said.
    /// </summary>
    public event Action<int, byte[]>? Received;

    /// <summary>A connection that had been identified has ended, by its number.</summary>
    public event Action<int>? Disconnected;

    /// <summary>A client was let in: its connection's number and its process, before any of its frames is heard.</summary>
    public event Action<int, int>? Opened;

    /// <summary>How many clients were refused, for the tests and the log.</summary>
    public int Refused => Volatile.Read(ref _refused);

    /// <summary>How many identified clients hold the channel now.</summary>
    public int Connected
    {
        get
        {
            lock (_gate)
            {
                return _clients.Count;
            }
        }
    }

    /// <summary>The pipe's name for this Windows user, so two users on one computer never share one.</summary>
    public static string NameFor(SecurityIdentifier user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return $"Toesig.Extension.{user.Value}";
    }

    /// <summary>Starts listening.</summary>
    public void Start() => _running = Task.Run(() => ListenAsync(_stop.Token));

    /// <summary>Sends a frame to every identified client, each one write at a time; true when at least one took it.</summary>
    public Task<bool> SendAsync(byte[] payload) => SendAsync(payload, _ => true);

    /// <summary>Sends a frame to each connection <paramref name="to"/> names by its number, one at a time per connection.</summary>
    public async Task<bool> SendAsync(byte[] payload, Func<int, bool> to)
    {
        ArgumentNullException.ThrowIfNull(to);
        byte[] frame = LocalFraming.Encode(payload);
        Client[] clients;
        lock (_gate)
        {
            clients = [.. _clients.Where(client => to(client.Number))];
        }

        bool any = false;
        foreach (Client client in clients)
        {
            any |= await client.SendAsync(frame, _log).ConfigureAwait(false);
        }

        return any;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stop.Cancel();
        Client[] clients;
        lock (_gate)
        {
            clients = [.. _clients];
        }

        foreach (Client client in clients)
        {
            client.Close();
        }

        // The token source is left to the collector if the loop does not end in time, so nothing still holding it meets it disposed.
        try
        {
            if (_running?.Wait(TimeSpan.FromSeconds(2)) != false)
            {
                _stop.Dispose();
            }
        }
        catch (AggregateException)
        {
            // Its end, whatever it was, never keeps the agent from stopping.
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Each pipe is handed to its connection, which disposes it when the client goes, or disposed here when it never connects.")]
    private async Task ListenAsync(CancellationToken stop)
    {
        TimeSpan pause = TimeSpan.FromSeconds(1);
        while (!stop.IsCancellationRequested)
        {
            // Every instance in use: the next is made when one frees, looked for each second and not said, since nothing is wrong.
            if (Connected >= MaximumClients)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            NamedPipeServerStream pipe;
            try
            {
                // Buffers of its own each way, so a frame written is not held until the other end reads it.
                pipe = new NamedPipeServerStream(_name, PipeDirection.InOut, MaximumClients, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 64 * 1024, 64 * 1024);
                pause = TimeSpan.FromSeconds(1);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The name is held by another (a second agent, or another user's process): tried again, the pause growing, and said.
                _log($"the extension's channel could not listen ({error.GetType().Name}); it tries again in {(int)pause.TotalSeconds} seconds");
                try
                {
                    await Task.Delay(pause, stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                pause = TimeSpan.FromSeconds(Math.Min(30, pause.TotalSeconds * 2));
                continue;
            }

            try
            {
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                pipe.Dispose();
                return;
            }
            catch (IOException)
            {
                // A client that connected and went at once: a new instance listens straight away.
                pipe.Dispose();
                continue;
            }

            // Served on its own, the next instance already listening when the loop comes round.
            NamedPipeServerStream connected = pipe;
            _ = Task.Run(() => ServeAsync(connected, stop), CancellationToken.None);
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        int number = Interlocked.Increment(ref _connections);
        var client = new Client(pipe, number);
        bool identified = false;
        try
        {
            if (!Identified(pipe))
            {
                Interlocked.Increment(ref _refused);
                _log("a client of the extension's channel was refused: it is not this Windows user's in this session, or Windows would not say whose it is");
                return;
            }

            lock (_gate)
            {
                _clients.Add(client);
            }

            identified = true;
            Opened?.Invoke(number, PeerIdentity.ClientOf(pipe) ?? 0);
            while (await LocalFraming.ReadAsync(pipe, stop).ConfigureAwait(false) is { } frame)
            {
                Received?.Invoke(number, frame);
            }
        }
        catch (OperationCanceledException)
        {
            // The agent is stopping.
        }
#pragma warning disable CA1031 // Whatever one connection meets, a handler's fault among it, ends that connection only, and is said.
        catch (Exception error)
#pragma warning restore CA1031
        {
            _log($"the extension's channel closed a connection ({error.GetType().Name})");
        }
        finally
        {
            lock (_gate)
            {
                _clients.Remove(client);
            }

            client.Close();
            if (identified)
            {
                Disconnected?.Invoke(number);
            }
        }
    }

    // The client runs as this agent's own Windows user, in its own session, as Windows says; one Windows will not identify is refused.
    private bool Identified(NamedPipeServerStream pipe) =>
        PeerIdentity.ClientOf(pipe) is { } pid && PeerIdentity.SessionOf(pipe) == _session && _identify(pid) is { } user && user == _self;

    // One browser's connection: its writes one at a time, and a write that waits past the patience lets the client go.
    private sealed class Client(NamedPipeServerStream pipe, int number) : IDisposable
    {
        public int Number { get; } = number;

        private readonly SemaphoreSlim _writing = new(1, 1);
        private int _closed;

        public async Task<bool> SendAsync(byte[] frame, Action<string> log)
        {
            if (Volatile.Read(ref _closed) != 0)
            {
                return false;
            }

            using var patience = new CancellationTokenSource(SendPatience);
            try
            {
                await _writing.WaitAsync(patience.Token).ConfigureAwait(false);
                try
                {
                    await pipe.WriteAsync(frame, patience.Token).ConfigureAwait(false);
                    return true;
                }
                finally
                {
                    _writing.Release();
                }
            }
            catch (OperationCanceledException)
            {
                log("a client of the extension's channel stopped reading, so it was let go");
                Close();
                return false;
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            {
                return false;
            }
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
            {
                pipe.Dispose();
                _writing.Dispose();
            }
        }

        public void Dispose() => Close();
    }
}
