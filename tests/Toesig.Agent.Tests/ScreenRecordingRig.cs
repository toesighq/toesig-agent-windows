using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Protocol;
using Toesig.Agent.Core.Video;

namespace Toesig.Agent.Tests;

/// <summary>The recording's orders as the relay writes them, and the names they use.</summary>
internal static class RecordingOrders
{
    public static readonly Guid Membership = Guid.Parse("c0b1a2d3-0001-4a5b-8c9d-0e1f2a3b4c5d");
    public static readonly Guid Another = Guid.Parse("c0b1a2d3-0002-4a5b-8c9d-0e1f2a3b4c5d");
    public static readonly Guid Recording = Guid.Parse("0f3a7c55-9d1e-4b2a-8c46-1f2e3d4c5b6a");
    public static readonly Guid Second = Guid.Parse("0f3a7c55-9d1e-4b2a-8c46-1f2e3d4c5b6b");
    public static readonly Guid Third = Guid.Parse("0f3a7c55-9d1e-4b2a-8c46-1f2e3d4c5b6c");

    public static string Keep(string? membership = null, int keepSeconds = 300, int keyframeSeconds = 10, int maxWidth = 1920, int maxFps = 10, int maxBits = 800_000, int maxKeptBytes = 33_554_432, string extra = "") =>
        "{\"type\":\"recordingKeep\",\"membershipId\":\"" + (membership ?? Membership.ToString("D")) + "\",\"keepSeconds\":" + Text(keepSeconds) + ",\"keyframeSeconds\":" + Text(keyframeSeconds)
        + ",\"maxWidth\":" + Text(maxWidth) + ",\"maxFps\":" + Text(maxFps) + ",\"maxBitsPerSecond\":" + Text(maxBits) + ",\"maxKeptBytes\":" + Text(maxKeptBytes) + extra + "}";

    public static string Start(string? recording = null, string? membership = null, long elapsedMs = 0, long? fromMs = null, long? endMs = null, long? firstSequence = 0, int maxSeconds = 3600, string extra = "") =>
        "{\"type\":\"recordingStart\",\"membershipId\":\"" + (membership ?? Membership.ToString("D")) + "\",\"recordingId\":\"" + (recording ?? Recording.ToString("D")) + "\",\"elapsedMs\":" + Text(elapsedMs)
        + (fromMs is { } from ? ",\"fromMs\":" + Text(from) : "") + (endMs is { } end ? ",\"endMs\":" + Text(end) : "")
        + (firstSequence is { } first ? ",\"firstSequence\":" + Text(first) : "") + ",\"maxSeconds\":" + Text(maxSeconds) + extra + "}";

    public static string Stop(string? recording = null, string? membership = null, long endMs = 0, string reason = "STOPPED") =>
        "{\"type\":\"recordingStop\",\"membershipId\":\"" + (membership ?? Membership.ToString("D")) + "\",\"recordingId\":\"" + (recording ?? Recording.ToString("D")) + "\",\"endMs\":" + Text(endMs) + ",\"reason\":\"" + reason + "\"}";

    public static string Ack(string? recording, long sequence, long? fromMs = null, string extra = "") =>
        "{\"type\":\"recordingAck\",\"recordingId\":\"" + (recording ?? Recording.ToString("D")) + "\",\"sequence\":" + Text(sequence) + (fromMs is { } from ? ",\"fromMs\":" + Text(from) : "") + extra + "}";

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Rows compared as what they hold, and shown whole where they differ.</summary>
internal static class Rows
{
    public static string Of<T>(IEnumerable<T> rows) => string.Join(", ", rows);

    /// <summary>Whether <paramref name="numbers"/> has every number from its first to its last, once and in order.</summary>
    public static bool Unbroken(IReadOnlyList<int> numbers) => numbers.Count > 0 && numbers.SequenceEqual(Enumerable.Range(numbers[0], numbers.Count));
}

/// <summary>A picture in a chunk, with the number the stand-in screen gave it.</summary>
internal readonly record struct ReadPicture(int AtMs, bool IsKeyframe, int Number, int Bytes);

/// <summary>A chunk, read as strictly as the server reads it: null for anything its own parser refuses.</summary>
internal sealed record ReadChunk(Guid Recording, bool Last, IReadOnlyList<ReadPicture> Pictures)
{
    public static ReadChunk? Of(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 20 or > 1_048_576 || bytes[0] != 1 || (bytes[1] & 0xFE) != 0)
        {
            return null;
        }

        bool last = bytes[1] == 1;
        int count = BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]);
        if (count > 600 || (count == 0 && !last))
        {
            return null;
        }

        var recording = new Guid(bytes.Slice(4, 16), bigEndian: true);
        var read = new List<ReadPicture>();
        int offset = 20;
        while (offset < bytes.Length)
        {
            if (offset + 8 > bytes.Length)
            {
                return null;
            }

            int at = BinaryPrimitives.ReadInt32BigEndian(bytes[offset..]);
            byte flags = bytes[offset + 4];
            int length = (int)(BinaryPrimitives.ReadUInt32BigEndian(bytes[(offset + 4)..]) & 0xFFFFFF);
            offset += 8;
            if ((flags & 0xFE) != 0 || (read.Count > 0 && at <= read[^1].AtMs) || length == 0 || offset + length > bytes.Length)
            {
                return null;
            }

            // Enhanced screen view's payload: a keyframe carries its description and nothing else does.
            ReadOnlySpan<byte> picture = bytes.Slice(offset, length);
            if (picture.Length <= 4 || picture[0] != 1 || (picture[1] == 1) != (flags == 1))
            {
                return null;
            }

            int units = 4 + BinaryPrimitives.ReadUInt16BigEndian(picture[2..]);
            if (units + 8 > picture.Length || (flags == 1) != (units > 4))
            {
                return null;
            }

            read.Add(new ReadPicture(at, flags == 1, BinaryPrimitives.ReadInt32BigEndian(picture[(units + 4)..]), length));
            offset += length;
        }

        return read.Count == count ? new ReadChunk(recording, last, read) : null;
    }
}

/// <summary>
/// The screen and its encoder, as the real one behaves: the first picture of each start is a keyframe, another comes every
/// <c>KeyframeSeconds</c> or when one is asked for, every other picture depends on the one before, and one still being encoded arrives after
/// a stop. Its pictures are numbered.
/// </summary>
internal sealed class FakeRecordedScreen(Func<long> clock) : IRecordingSource
{
    // How a keyframe is decoded (avcC), the Mac's own test's.
    private static readonly byte[] _description = Convert.FromHexString("01640033ffe100042764003301000228ee");

    private readonly Lock _gate = new();
    private readonly List<Action<byte[], bool>> _deliveries = [];
    private Action<string>? _failing;
    private bool _keyframeNext = true;
    private long _lastKeyframeAt;
    private long _begunAt;
    private int _refusals;
    private string _refusal = "";

    /// <summary>What every start asked for.</summary>
    public List<RecordingLimits> Starts { get; } = [];

    public int Closes { get; private set; }

    public int KeyframesAsked { get; private set; }

    public bool IsRunning { get; private set; }

    public int LastNumber { get; private set; }

    /// <summary>Pictures whose bytes were still in the memory they were handed over in, once they had been taken.</summary>
    public int LeftInMemory { get; private set; }

    /// <summary>What a close answers: whether everything of it has ended.</summary>
    public bool ClosesInTime { get; set; } = true;

    /// <summary>Every capture dies this long after it was begun, and says nothing of it.</summary>
    public long? DiesAfterMs { get; set; }

    /// <summary>Whether a picture comes out of the encoder now.</summary>
    public bool MakesPictures => IsRunning && (DiesAfterMs is not { } after || clock() - _begunAt <= after);

    public void RefuseNext(int times, string why = "Windows would not give the screen")
    {
        lock (_gate)
        {
            (_refusals, _refusal) = (times, why);
        }
    }

    public string? Start(RecordingLimits limits, Action<byte[], bool> deliver, Action<string> failed)
    {
        lock (_gate)
        {
            Starts.Add(limits);
            _deliveries.Add(deliver);
            _failing = failed;
            _keyframeNext = true;
            IsRunning = true;
            _begunAt = clock();
            return _refusals > 0 && _refusals-- > 0 ? _refusal : null;
        }
    }

    public bool Close(TimeSpan patience)
    {
        lock (_gate)
        {
            Closes++;
            IsRunning = false;
            _failing = null;
            return ClosesInTime;
        }
    }

    public void Keyframe()
    {
        lock (_gate)
        {
            KeyframesAsked++;
            _keyframeNext = true;
        }
    }

    /// <summary>One picture out of the encoder of <paramref name="bytes"/> bytes, numbered, by the capture begun <paramref name="ago"/> starts before the newest.</summary>
    public int Picture(int bytes = 200, int ago = 0, bool? keyframe = null)
    {
        Action<byte[], bool>? deliver;
        byte[] payload;
        bool isKeyframe;
        int number;
        lock (_gate)
        {
            long now = clock();
            isKeyframe = keyframe ?? (_keyframeNext || now - _lastKeyframeAt >= (Starts.Count > 0 ? Starts[^1].KeyframeSeconds : 3600) * 1000L);

            // One from an older capture says nothing about what this one makes next.
            if (isKeyframe && ago == 0)
            {
                (_keyframeNext, _lastKeyframeAt) = (false, now);
            }

            number = ++LastNumber;
            byte[] description = isKeyframe ? _description : [];
            payload = new byte[4 + description.Length + bytes];
            (payload[0], payload[1]) = (1, isKeyframe ? (byte)1 : (byte)0);
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(2), (ushort)description.Length);
            description.CopyTo(payload, 4);
            Span<byte> units = payload.AsSpan(4 + description.Length);
            units.Fill(isKeyframe ? (byte)0x65 : (byte)0x41);
            BinaryPrimitives.WriteInt32BigEndian(units, bytes - 4);
            BinaryPrimitives.WriteInt32BigEndian(units[4..], number);
            int index = _deliveries.Count - 1 - ago;
            deliver = index >= 0 ? _deliveries[index] : null;
        }

        deliver?.Invoke(payload, isKeyframe);
        if (deliver is not null && payload.AsSpan().ContainsAnyExcept((byte)0))
        {
            LeftInMemory++;
        }

        return number;
    }

    /// <summary>The capture says that it has stopped working.</summary>
    public void Fail(string why)
    {
        Action<string>? failing;
        lock (_gate)
        {
            failing = _failing;
        }

        failing?.Invoke(why);
    }
}

/// <summary>A screen's lock that a test turns.</summary>
internal sealed class TurnedLock : IScreenLock
{
    public bool Locked { get; set; }

    public bool IsLocked => Locked;
}

/// <summary>The recording's service with a clock, a screen and a wire that the test holds, and nothing else.</summary>
[SupportedOSPlatform("windows")]
internal sealed class RecorderRig : IDisposable
{
    private int _acknowledged;

    public RecorderRig(string? never = null)
    {
        Screen = new FakeRecordedScreen(() => Now);
        Service = new ScreenRecording(Screen, new RecordingSurroundings
        {
            StillHeld = Held.Contains,
            BannerShows = () => Banner,
            Send = Take,
            Failed = (membership, recording, detail) => Failures.Add((membership, recording, detail)),
            Note = Notes.Add,
            ScreenLock = ScreenLock,
            MainDisplay = () => Display,
            Clock = () => Now,
        }, time: null, never);
    }

    public long Now { get; set; } = 10_000_000;

    public FakeRecordedScreen Screen { get; }

    public ScreenRecording Service { get; }

    public TurnedLock ScreenLock { get; } = new();

    public HashSet<Guid> Held { get; } = [RecordingOrders.Membership];

    public bool Banner { get; set; } = true;

    public string Display { get; set; } = "1 1920x1080";

    public bool WireOpen { get; set; } = true;

    public List<RecordingChunkOut> Sent { get; } = [];

    /// <summary>Called as a chunk is handed over, under the recording's own lock.</summary>
    public Action? Taking { get; set; }

    public List<(Guid Membership, Guid? Recording, string Detail)> Failures { get; } = [];

    public List<string> Notes { get; } = [];

    public IReadOnlyList<ReadChunk?> Chunks => [.. Sent.Select(sent => ReadChunk.Of(sent.Payload))];

    public IReadOnlyList<ReadPicture> Pictures => PicturesFrom(0);

    public IReadOnlyList<ReadPicture> PicturesFrom(int chunk) => [.. Chunks.Skip(chunk).SelectMany(read => read?.Pictures ?? [])];

    public bool Noted(string words) => Notes.Exists(line => line.Contains(words, StringComparison.Ordinal));

    public void Keep(string? order = null) => Service.Keep(RecordingWire.Keep(Read(order ?? RecordingOrders.Keep()))!);

    public void Start(string? order = null, long connection = 1) => Service.Start(RecordingWire.Start(Read(order ?? RecordingOrders.Start()))!, connection);

    public void Stop(string order) => Service.Stop(RecordingWire.Stop(Read(order))!);

    public void Ack(long sequence, Guid? recording = null, long? fromMs = null, long connection = 1) =>
        Service.Taken(RecordingWire.Ack(Read(RecordingOrders.Ack((recording ?? RecordingOrders.Recording).ToString("D"), sequence, fromMs)))!, connection);

    /// <summary>
    /// <paramref name="seconds"/> of the screen, <paramref name="perSecond"/> pictures in each and the service's own look once a second. Every
    /// chunk is acknowledged as it is sent where <paramref name="acknowledging"/> says so.
    /// </summary>
    public void Run(int seconds, int perSecond = 2, int bytes = 200, bool acknowledging = false)
    {
        for (int second = 0; second < seconds; second++)
        {
            for (int picture = 0; picture < perSecond; picture++)
            {
                Now += 1000 / perSecond;
                if (Screen.MakesPictures)
                {
                    _ = Screen.Picture(bytes);
                }
            }

            Service.Tick();
            if (acknowledging)
            {
                AcknowledgeAll();
            }
        }
    }

    /// <summary>Acknowledges everything sent, and what that sends, until nothing more comes; each with the keyframe that is safe, where one is given.</summary>
    public void AcknowledgeAll(long connection = 1, long? fromMs = null)
    {
        while (_acknowledged < Sent.Count)
        {
            RecordingChunkOut chunk = Sent[_acknowledged++];
            if (chunk.Connection == connection)
            {
                Ack(chunk.Sequence, chunk.Recording, fromMs, connection);
            }
        }
    }

    public void Dispose() => Service.Dispose();

    /// <summary>An order as the agent takes it: what the schema copy passed.</summary>
    public static JsonElement Read(string order) =>
        InboundMessages.ForThisAgent().Accept(order) is AcceptedMessage accepted ? accepted.Body : throw new InvalidOperationException($"the schema copy refuses {order}");

    private bool Take(RecordingChunkOut chunk)
    {
        if (!WireOpen)
        {
            return false;
        }

        Taking?.Invoke();
        Sent.Add(chunk);
        return true;
    }
}
