using System.Runtime.Versioning;
using Toesig.Agent.Core.Video.Windows;

namespace Toesig.Agent.Core.Video;

/// <summary>A place in the ring: the picture that comes next, whether or not it is here yet. Group numbers only go up.</summary>
public readonly record struct RecordingPlace(long Group, int Picture);

/// <summary>One picture that is held: when it was, on the service's clock, whether it is a keyframe and how long its payload is.</summary>
public readonly record struct HeldPicture(long At, bool IsKeyframe, int Length, Action<Span<byte>> CopyTo);

/// <summary>
/// The last minutes of a screen, in this computer's memory and nowhere else (W59-S2-AC1, ADR-0120, as the macOS agent's RecordingRing).
/// Held by whole keyframe groups: a picture can be decoded only after the ones before it back to a keyframe, so a group is kept whole or
/// let go of whole, and what is kept can always begin at its first picture. Their bytes are in memory that Windows does not write to its
/// page file (<see cref="LockedMemory"/>), taken at the first picture and given back to Windows, cleared, once nothing is held. It knows
/// nothing of files and has no lock and no clock: the service that owns it uses it under its own and says what time it is.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RecordingRing : IDisposable
{
    // Beside the bytes that may be held, what whole blocks leave unused at the end of each group: 31 of them in five minutes, and as many again.
    private const int SpareBlocks = 64;

    private readonly List<Group> _groups = [];
    private LockedMemory? _memory;
    private long _nextNumber;
    private long _lastAt = long.MinValue;

    /// <summary>How many bytes of pictures are held.</summary>
    public int Bytes { get; private set; }

    /// <summary>How many pictures are held.</summary>
    public int Pictures => _groups.Sum(g => g.Pictures.Count);

    /// <summary>When the oldest picture was, or null where nothing is held.</summary>
    public long? OldestAt => _groups.Count > 0 ? _groups[0].Pictures[0].At : null;

    /// <summary>When the last picture was, or null where nothing is held.</summary>
    public long? NewestAt => _groups.Count > 0 ? _groups[^1].Pictures[^1].At : null;

    /// <summary>The place of a group that has not come yet.</summary>
    public RecordingPlace Upcoming => new(_nextNumber, 0);

    /// <summary>The memory it is in, while anything is held, for the tests.</summary>
    internal LockedMemory? Memory => _memory;

    /// <summary>
    /// Adds a picture: a keyframe begins a group, and any other belongs to the last one. False where there is no group for it to belong to
    /// or Windows gave no memory it would lock. Always later than the one before, by a millisecond if it has to be: the server refuses a
    /// whole chunk for two pictures of one moment.
    /// </summary>
    public bool Add(long at, bool isKeyframe, ReadOnlySpan<byte> payload, int maxBytes)
    {
        if (payload.IsEmpty || (!isKeyframe && _groups.Count == 0))
        {
            return false;
        }

        _memory ??= new LockedMemory((Math.Max(maxBytes, payload.Length) / LockedMemory.BlockBytes) + SpareBlocks);
        Group group = isKeyframe ? new Group(_nextNumber) : _groups[^1];

        // Where no block is to be had, the oldest gives way to the newest, but never the group being added to.
        while (!Room(group, payload.Length))
        {
            if (_groups.Count == 0 || ReferenceEquals(_groups[0], group))
            {
                if (isKeyframe)
                {
                    LetGoOf(group);
                }

                return false;
            }

            DropOldest();
        }

        Write(group, payload);
        long when = _lastAt == long.MinValue ? at : Math.Max(at, _lastAt + 1);
        _lastAt = when;
        group.Pictures.Add((when, group.Length, payload.Length));
        group.Length += payload.Length;
        Bytes += payload.Length;
        if (isKeyframe)
        {
            _groups.Add(group);
            _nextNumber++;
        }

        return true;
    }

    /// <summary>
    /// Lets go of what is no longer wanted, the oldest group first, and says whether the group that was being added to went with it. A group
    /// goes when the one after it began at <paramref name="since"/> or before, so that what is left still reaches back to then, unless it is
    /// <paramref name="needed"/>: something of it, or of one before it, is not safe with the server yet. And whatever is needed, the oldest
    /// goes while there are more than <paramref name="maxBytes"/>.
    /// </summary>
    public bool LetGo(long since, long? needed, int maxBytes)
    {
        while (_groups.Count > 1 && _groups[1].Pictures[0].At <= since && (needed is not { } first || _groups[0].Number < first))
        {
            DropOldest();
        }

        while (_groups.Count > 1 && Bytes > maxBytes)
        {
            DropOldest();
        }

        // One group larger than everything that may be held: no keyframe has come for a long time. It goes too, and the next keyframe begins.
        if (Bytes <= maxBytes)
        {
            return false;
        }

        DropOldest();
        return true;
    }

    /// <summary>Lets go of everything there and then, its memory cleared and given back to Windows. Places still mean what they meant.</summary>
    public void Clear()
    {
        _groups.Clear();
        Bytes = 0;
        _memory?.Dispose();
        _memory = null;
    }

    public void Dispose() => Clear();

    /// <summary>The first group whose keyframe was at <paramref name="at"/> or later, or the one that has not come yet.</summary>
    public RecordingPlace FirstKeyframe(long at)
    {
        foreach (Group group in _groups)
        {
            if (group.Pictures[0].At >= at)
            {
                return new RecordingPlace(group.Number, 0);
            }
        }

        return Upcoming;
    }

    /// <summary>
    /// The picture at a place, moving the place on where it has to be: past the end of a group to the next one, and past what was let go of
    /// to the oldest that is left. Null where it has not come yet.
    /// </summary>
    public HeldPicture? At(ref RecordingPlace place)
    {
        if (_groups.Count == 0)
        {
            // Nothing is held. What this place was waiting for is either still to come or gone, and the next group is next either way.
            if (place.Group < _nextNumber)
            {
                place = Upcoming;
            }

            return null;
        }

        long oldest = _groups[0].Number;
        if (place.Group < oldest)
        {
            place = new RecordingPlace(oldest, 0);
        }

        while (place.Group - oldest < _groups.Count)
        {
            Group group = _groups[(int)(place.Group - oldest)];
            if (place.Picture < group.Pictures.Count)
            {
                (long at, int offset, int length) = group.Pictures[place.Picture];
                return new HeldPicture(at, place.Picture == 0, length, into => Read(group, offset, into[..length]));
            }

            // The last group may still grow; an earlier one is finished.
            if (group.Number + 1 >= _nextNumber)
            {
                return null;
            }

            place = new RecordingPlace(place.Group + 1, 0);
        }

        return null;
    }

    private bool Room(Group group, int more)
    {
        while ((long)group.Blocks.Count * LockedMemory.BlockBytes < (long)group.Length + more)
        {
            if (_memory!.Take() is not { } block)
            {
                return false;
            }

            group.Blocks.Add(block);
        }

        return true;
    }

    private void Write(Group group, ReadOnlySpan<byte> from)
    {
        int at = group.Length;
        while (!from.IsEmpty)
        {
            Span<byte> here = _memory!.Block(group.Blocks[at / LockedMemory.BlockBytes])[(at % LockedMemory.BlockBytes)..];
            int now = Math.Min(here.Length, from.Length);
            from[..now].CopyTo(here);
            from = from[now..];
            at += now;
        }
    }

    private void Read(Group group, int at, Span<byte> into)
    {
        while (!into.IsEmpty)
        {
            ReadOnlySpan<byte> here = _memory!.Block(group.Blocks[at / LockedMemory.BlockBytes])[(at % LockedMemory.BlockBytes)..];
            int now = Math.Min(here.Length, into.Length);
            here[..now].CopyTo(into);
            into = into[now..];
            at += now;
        }
    }

    private void DropOldest()
    {
        Group oldest = _groups[0];
        _groups.RemoveAt(0);
        Bytes -= oldest.Length;
        LetGoOf(oldest);
    }

    private void LetGoOf(Group group)
    {
        foreach (int block in group.Blocks)
        {
            _memory?.GiveBack(block);
        }

        group.Blocks.Clear();
    }

    // A keyframe and what depends on it, its pictures' bytes one after another in blocks of its own.
    private sealed class Group(long number)
    {
        public long Number { get; } = number;

        public List<(long At, int Offset, int Length)> Pictures { get; } = [];

        public List<int> Blocks { get; } = [];

        public int Length { get; set; }
    }
}
