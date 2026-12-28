using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Toesig.Agent.Core.Video.Windows;

/// <summary>
/// Memory that Windows does not write to its page file (W59-S2-AC1, ADR-0120): one stretch of addresses, its blocks committed and locked
/// into memory (VirtualLock) as they are taken, and cleared, unlocked and given back to Windows as they are let go of. The process's own
/// least working set is raised as far as the lock needs, which a standard user may do for their own process. A block that Windows will not
/// lock is not given out at all, so nothing is ever held where it could be written to a disk. The whole stretch is left out of any crash
/// report Windows makes. Hibernation writes all of memory whatever a program asks; that is in the threat model. Not thread-safe: its owner
/// uses it under a lock of its own.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class LockedMemory : IDisposable
{
    /// <summary>One block: what Windows gives addresses out in.</summary>
    public const int BlockBytes = 65_536;

    private const uint Reserve = 0x2000, Commit = 0x1000, Decommit = 0x4000, Release = 0x8000;
    private const uint ReadWrite = 0x04, NoAccess = 0x01;

    // What the rest of the process keeps of its least working set, and how far it is raised at a time.
    private const nuint Beside = 8 * 1024 * 1024;
    private const nuint Step = 4 * 1024 * 1024;

    // One process has one least working set, whoever raises it: what every stretch has locked together.
    private static readonly Lock _process = new();
    private static nuint _lockedInAll;
    private static nuint _raisedTo;

    private readonly Stack<int> _free = new();
    private readonly HashSet<int> _taken = [];
    private byte* _start;

    /// <summary>Addresses for <paramref name="blocks"/> blocks, none of them taken yet.</summary>
    public LockedMemory(int blocks)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(blocks, 1);
        Bytes = checked(blocks * BlockBytes);
        _start = (byte*)NativeMethods.VirtualAlloc(null, (nuint)Bytes, Reserve, NoAccess);
        for (int block = blocks - 1; _start is not null && block >= 0; block--)
        {
            _free.Push(block);
        }

        LeftOutOfReports = _start is not null && NativeMethods.WerRegisterExcludedMemoryBlock(_start, (uint)Bytes) >= 0;
    }

    /// <summary>The most it can hold.</summary>
    public int Bytes { get; }

    /// <summary>How many blocks are taken, and so locked.</summary>
    public int Taken => _taken.Count;

    /// <summary>Whether Windows leaves it out of a crash report.</summary>
    public bool LeftOutOfReports { get; }

    /// <summary>A block, zeroed and locked into memory; null when none is left or Windows will not lock one.</summary>
    public int? Take()
    {
        if (!_free.TryPeek(out int block) || !MakeRoom())
        {
            return null;
        }

        byte* at = _start + ((long)block * BlockBytes);
        if (NativeMethods.VirtualAlloc(at, BlockBytes, Commit, ReadWrite) is null)
        {
            Locked(-1);
            return null;
        }

        if (!NativeMethods.VirtualLock(at, BlockBytes))
        {
            _ = NativeMethods.VirtualFree(at, BlockBytes, Decommit);
            Locked(-1);
            return null;
        }

        _ = _free.Pop();
        _ = _taken.Add(block);
        return block;
    }

    /// <summary>What a taken block holds.</summary>
    public Span<byte> Block(int block) => _taken.Contains(block)
        ? new Span<byte>(_start + ((long)block * BlockBytes), BlockBytes)
        : throw new InvalidOperationException("that block is not taken");

    /// <summary>Clears a block and gives it back to Windows.</summary>
    public void GiveBack(int block)
    {
        if (!_taken.Contains(block))
        {
            return;
        }

        Block(block).Clear();
        byte* at = _start + ((long)block * BlockBytes);
        _ = _taken.Remove(block);
        _ = NativeMethods.VirtualUnlock(at, BlockBytes);
        _ = NativeMethods.VirtualFree(at, BlockBytes, Decommit);
        _free.Push(block);
        Locked(-1);
    }

    public void Dispose()
    {
        if (_start is null)
        {
            return;
        }

        foreach (int block in _taken.ToArray())
        {
            GiveBack(block);
        }

        if (LeftOutOfReports)
        {
            _ = NativeMethods.WerUnregisterExcludedMemoryBlock(_start);
        }

        _ = NativeMethods.VirtualFree(_start, 0, Release);
        _start = null;
        _free.Clear();
    }

    /// <summary>Whether Windows has the first page of a taken block locked into memory, asked of Windows itself, for the tests.</summary>
    internal bool IsLocked(int block)
    {
        nuint[] entry = [(nuint)(_start + ((long)block * BlockBytes)), 0];
        fixed (nuint* asked = entry)
        {
            // PSAPI_WORKING_SET_EX_BLOCK: bit 0 is valid, bit 22 locked.
            return NativeMethods.K32QueryWorkingSetEx(-1, asked, (uint)(2 * sizeof(nuint))) && (entry[1] & 1) != 0 && (entry[1] & (1u << 22)) != 0;
        }
    }

    // Room in the least working set for one more block, raised a step at a time; a refusal is found by the lock itself, which then fails.
    private static bool MakeRoom()
    {
        lock (_process)
        {
            _lockedInAll += BlockBytes;
            if (_lockedInAll + Beside > _raisedTo)
            {
                nuint least = _lockedInAll + Beside + Step;
                if (NativeMethods.SetProcessWorkingSetSize(-1, least, least + (256 * 1024 * 1024)))
                {
                    _raisedTo = least;
                }
            }

            return true;
        }
    }

    private static void Locked(int blocks)
    {
        lock (_process)
        {
            _lockedInAll = (nuint)((long)_lockedInAll + ((long)blocks * BlockBytes));
        }
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern void* VirtualAlloc(void* address, nuint size, uint type, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool VirtualFree(void* address, nuint size, uint type);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool VirtualLock(void* address, nuint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool VirtualUnlock(void* address, nuint size);

        // -1 is the current process's own handle.
        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetProcessWorkingSetSize(nint process, nuint least, nuint most);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool K32QueryWorkingSetEx(nint process, void* entries, uint size);

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int WerRegisterExcludedMemoryBlock(void* address, uint size);

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int WerUnregisterExcludedMemoryBlock(void* address);
    }
}
