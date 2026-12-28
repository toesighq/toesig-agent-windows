using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Diagnostics;

namespace Toesig.Agent.Core.Enrolment;

/// <summary>What reading the kept credential found (ADR-0078 decision 4). Only <see cref="None"/> sends the agent to enrolment.</summary>
public enum CredentialState
{
    /// <summary>No credential is kept: the agent is not enrolled.</summary>
    None,

    /// <summary>The credential kept for this configuration's server and relay.</summary>
    Kept,

    /// <summary>A credential is kept for another server or relay: the configuration changed after enrolment, so none is sent.</summary>
    ForOtherDestinations,

    /// <summary>The kept credential will not open: damaged, too large, not in this format, another user's or a key DPAPI has lost.</summary>
    WillNotOpen,

    /// <summary>The kept credential could not be read just now (held open or refused): tried again later, never a reason to enrol.</summary>
    Unreadable,
}

/// <summary>
/// The device credential (ADR-0032), kept with DPAPI for the current user and bound to its destinations, the origins of the
/// configuration's server and relay (ADR-0078), with the device id the server issued it for (ADR-0079 decision 7). Only the protected
/// blob is kept, never the secret itself. The destinations are written
/// beside the blob and are DPAPI's extra entropy, so the blob opens only for the destinations it was saved for. A new credential
/// replaces the old one whole, through a file of its own beside it, and a save either keeps it or throws. Reading never throws: it
/// gives the credential or why there is none, logged by its kind and never with the secret.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CredentialStore(string path, Action<string>? log = null)
{
    /// <summary>The length of a device credential (ADR-0032).</summary>
    public const int SecretLength = 32;

    // The file's own format, and the record's inside the blob (the format byte, the device id and the secret): see ADR-0078 decision 5,
    // as ADR-0079 decision 7 amended it.
    private const byte Format = 1;
    private const int RecordLength = 1 + 16 + SecretLength;
    private const int LongestDestinations = 1024;
    private const int LargestFile = 16 * 1024;

    // CRYPTPROTECT_UI_FORBIDDEN: never ask the user anything.
    private const uint UiForbidden = 0x1;

    // What a save that stopped left behind is cleared once it is this old, never sooner, so a save in flight keeps its file.
    private static readonly TimeSpan _leftoverAge = TimeSpan.FromMinutes(10);

    // Windows refuses to rename over, or delete, a file another program has open, so either is tried again for about a second; a read
    // that meets a file held open, as another session's rename holds it for a moment, is tried again for about half a second.
    private const int HeldTries = 10;
    private const int ReadTries = 10;
    private static readonly TimeSpan _heldPause = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan _readPause = TimeSpan.FromMilliseconds(50);

    /// <summary>Where the agent keeps its credential: credential in its own folder, which uninstall removes (ADR-0072).</summary>
    public static string DefaultPath => System.IO.Path.Combine(AgentLog.Folder, "credential");

    public string Path { get; } = path;

    /// <summary>
    /// The origins the credential may be sent to, and no other: the server's and the relay's, each its scheme, host and port in the one
    /// spelling a validated configuration gives (ADR-0076), so a server typed in capitals or with a trailing slash is the same server.
    /// </summary>
    public static string DestinationsOf(LaunchConfiguration where)
    {
        ArgumentNullException.ThrowIfNull(where);
        return where.Server.GetLeftPart(UriPartial.Authority) + " " + where.Relay.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>
    /// Keeps the credential for this configuration's destinations, whole or not at all, replacing any earlier one. Throws when it could
    /// not, leaving the earlier one as it was: the server returns a credential once, so the caller says so plainly. The device id is
    /// the one the server issued the credential for, which <c>AgentHello</c> names.
    /// </summary>
    public void Save(LaunchConfiguration where, Guid deviceId, ReadOnlySpan<byte> secret)
    {
        if (secret.Length != SecretLength)
        {
            throw new ArgumentException($"a device credential is {SecretLength} bytes (ADR-0032)", nameof(secret));
        }

        if (deviceId == Guid.Empty)
        {
            throw new ArgumentException("a device credential belongs to a device, and the nil id names none", nameof(deviceId));
        }

        byte[] destinations = Encoding.UTF8.GetBytes(DestinationsOf(where));

        // Pinned, so no copy of the secret is left behind where the collector moved it.
        byte[] record = GC.AllocateArray<byte>(RecordLength, pinned: true);
        try
        {
            record[0] = Format;
            _ = deviceId.TryWriteBytes(record.AsSpan(1, 16), bigEndian: true, out _);
            secret.CopyTo(record.AsSpan(17));
            byte[] blob = Protect(record, destinations);

            byte[] file = new byte[5 + destinations.Length + blob.Length];
            file[0] = Format;
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(1), destinations.Length);
            destinations.CopyTo(file, 5);
            blob.CopyTo(file, 5 + destinations.Length);

            string folder = FolderOf(Path);
            Directory.CreateDirectory(folder);
            SweepLeftovers(folder, _leftoverAge);

            string kept = $"{Path}.{Guid.NewGuid():N}.new";
            bool replaced = false;
            try
            {
                using (var stream = new FileStream(kept, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(file);
                    stream.Flush(flushToDisk: true);
                }

                // A rename over the old file: the old one or the new one is kept, never half of either; the old one is gone after.
                Replace(kept, Path);
                replaced = true;
            }
            finally
            {
                if (!replaced)
                {
                    TryDelete(kept);
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(record);
        }
    }

    /// <summary>
    /// What is kept for this configuration's destinations: the credential and the device it is for, or why there is none. Never throws
    /// on what it finds.
    /// </summary>
    public CredentialState Load(LaunchConfiguration where, out Guid deviceId, out byte[]? secret)
    {
        string destinations = DestinationsOf(where);
        deviceId = Guid.Empty;
        secret = null;
        if (Read(out CredentialState unread) is not { } file)
        {
            return unread;
        }

        CredentialState state = Open(file, destinations, out deviceId, out secret, out string why);
        if (state == CredentialState.ForOtherDestinations)
        {
            log?.Invoke("the kept credential is for another server or relay, so none is sent: the launch configuration changed after enrolment");
        }
        else if (state == CredentialState.WillNotOpen)
        {
            log?.Invoke($"the kept credential will not open ({why}), so there is none until the school enrols this computer again");
        }

        return state;
    }

    /// <summary>Whether a credential for this configuration's destinations is kept here, and opens.</summary>
    public bool IsKept(LaunchConfiguration where)
    {
        CredentialState state = Load(where, out _, out byte[]? secret);
        if (secret is not null)
        {
            CryptographicOperations.ZeroMemory(secret);
        }

        return state == CredentialState.Kept;
    }

    /// <summary>
    /// What a credential file's bytes hold for this configuration's destinations: the credential and the device it is for, or why there
    /// is none.
    /// </summary>
    public static CredentialState Open(byte[] file, LaunchConfiguration where, out Guid deviceId, out byte[]? secret) =>
        Open(file, DestinationsOf(where), out deviceId, out secret, out _);

    /// <summary>
    /// Forgets the credential, with anything a save left beside it, however new (unenrolment, revocation). While another program holds
    /// the file it tries again for about a second, then throws and the caller tries later; what saves left is cleared either way. The
    /// caller stops saving before it deletes: a save whose rename lands after this has finished keeps its credential again.
    /// </summary>
    public void Delete()
    {
        string folder = FolderOf(Path);
        if (!Directory.Exists(folder))
        {
            return;
        }

        try
        {
            WhileHeld(() => File.Delete(Path));
        }
        finally
        {
            SweepLeftovers(folder, TimeSpan.Zero);
        }
    }

    private static CredentialState Open(byte[] file, string destinations, out Guid deviceId, out byte[]? secret, out string why)
    {
        ArgumentNullException.ThrowIfNull(file);
        deviceId = Guid.Empty;
        secret = null;
        if (file.Length < 5 || file[0] != Format)
        {
            why = "it is not in the agent's format";
            return CredentialState.WillNotOpen;
        }

        // The destinations, then at least one byte of blob after them.
        int length = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(1));
        if (length < 1 || length > LongestDestinations || length > file.Length - 6)
        {
            why = "its destinations are not in the agent's format";
            return CredentialState.WillNotOpen;
        }

        byte[] asked = Encoding.UTF8.GetBytes(destinations);
        if (!file.AsSpan(5, length).SequenceEqual(asked))
        {
            why = "it is for another server or relay";
            return CredentialState.ForOtherDestinations;
        }

        // The entropy is the destinations asked for, never the ones the file names, so a file edited to name them still will not open.
        if (Unprotect(file, 5 + length, asked, out int error) is not { } record)
        {
            why = $"DPAPI will not open it, Windows error 0x{error:X8}";
            return CredentialState.WillNotOpen;
        }

        try
        {
            Guid device = record.Length == RecordLength ? new Guid(record.AsSpan(1, 16), bigEndian: true) : Guid.Empty;
            if (record.Length != RecordLength || record[0] != Format || device == Guid.Empty)
            {
                why = "what it holds is not in the agent's format";
                return CredentialState.WillNotOpen;
            }

            deviceId = device;
            secret = record.AsSpan(17).ToArray();
            why = "";
            return CredentialState.Kept;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(record);
        }
    }

    // The file's bytes, or why there are none: none at all, larger than any credential or not readable just now. The file is shared
    // for reading and deleting while it is read, and held only as long as a read of a few hundred bytes takes.
    private byte[]? Read(out CredentialState why)
    {
        for (int tried = 1; ; tried++)
        {
            try
            {
                using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (stream.Length > LargestFile)
                {
                    log?.Invoke($"the kept credential is larger than any credential ({stream.Length} bytes), so it will not open");
                    why = CredentialState.WillNotOpen;
                    return null;
                }

                byte[] file = new byte[stream.Length];
                stream.ReadExactly(file);
                why = CredentialState.Kept;
                return file;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                why = CredentialState.None;
                return null;
            }
            catch (Exception error) when (tried < ReadTries && error is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(_readPause);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"the kept credential could not be read just now ({error.GetType().Name}), so the agent tries again later rather than enrolling");
                why = CredentialState.Unreadable;
                return null;
            }
        }
    }

    private static void Replace(string from, string to) => WhileHeld(() => File.Move(from, to, overwrite: true));

    // Does what Windows refuses while another program holds the file, trying again for about a second; the last refusal is thrown.
    private static void WhileHeld(Action act)
    {
        for (int tried = 1; ; tried++)
        {
            try
            {
                act();
                return;
            }
            catch (Exception error) when (tried < HeldTries && error is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(_heldPause);
            }
        }
    }

    // A save that stopped before its rename leaves a protected blob beside the credential, never the secret. Only files named as a
    // save names them are cleared, and only once they are old enough that no save can still be writing one. The sweep is a courtesy,
    // never a reason for a save to fail: one that will not go, or a folder that will not list, is left for a later sweep.
    private void SweepLeftovers(string folder, TimeSpan olderThan)
    {
        string prefix = System.IO.Path.GetFileName(Path) + ".";
        try
        {
            foreach (string leftover in Directory.EnumerateFiles(folder, prefix + "*.new"))
            {
                string name = System.IO.Path.GetFileName(leftover);
                if (name.Length != prefix.Length + 32 + ".new".Length || !Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _))
                {
                    continue;
                }

                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(leftover) >= olderThan)
                {
                    TryDelete(leftover);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The folder would not list just now: nothing is cleared, and the save goes on.
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Held by another save, or refused: a later sweep clears it.
        }
    }

    private static string FolderOf(string file) => System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file))!;

    private static byte[] Protect(byte[] data, byte[] entropy)
    {
        GCHandle pinnedData = GCHandle.Alloc(data, GCHandleType.Pinned);
        GCHandle pinnedEntropy = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        var output = default(Blob);
        try
        {
            var input = new Blob { Length = data.Length, Data = pinnedData.AddrOfPinnedObject() };
            var extra = new Blob { Length = entropy.Length, Data = pinnedEntropy.AddrOfPinnedObject() };
            if (!CryptProtectData(ref input, 0, ref extra, 0, 0, UiForbidden, ref output))
            {
                throw new CryptographicException($"DPAPI would not protect the credential, Windows error 0x{Marshal.GetLastPInvokeError():X8}");
            }

            byte[] blob = new byte[output.Length];
            Marshal.Copy(output.Data, blob, 0, output.Length);
            return blob;
        }
        finally
        {
            pinnedData.Free();
            pinnedEntropy.Free();
            if (output.Data != 0)
            {
                _ = LocalFree(output.Data);
            }
        }
    }

    // The record in the blob that starts at offset in file, or null with DPAPI's error number when it will not open.
    private static byte[]? Unprotect(byte[] file, int offset, byte[] entropy, out int error)
    {
        GCHandle pinnedFile = GCHandle.Alloc(file, GCHandleType.Pinned);
        GCHandle pinnedEntropy = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        var output = default(Blob);
        try
        {
            var input = new Blob { Length = file.Length - offset, Data = pinnedFile.AddrOfPinnedObject() + offset };
            var extra = new Blob { Length = entropy.Length, Data = pinnedEntropy.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref input, 0, ref extra, 0, 0, UiForbidden, ref output))
            {
                error = Marshal.GetLastPInvokeError();
                return null;
            }

            error = 0;
            byte[] record = GC.AllocateArray<byte>(output.Length, pinned: true);
            Marshal.Copy(output.Data, record, 0, output.Length);
            return record;
        }
        finally
        {
            pinnedFile.Free();
            pinnedEntropy.Free();
            if (output.Data != 0)
            {
                // The plain record DPAPI handed back is wiped before its memory goes back to Windows.
                ZeroNative(output.Data, output.Length);
                _ = LocalFree(output.Data);
            }
        }
    }

    private static void ZeroNative(nint memory, int length)
    {
        byte[] zeros = new byte[Math.Min(length, 4096)];
        for (int done = 0; done < length; done += zeros.Length)
        {
            Marshal.Copy(zeros, 0, memory + done, Math.Min(zeros.Length, length - done));
        }
    }

    // DATA_BLOB.
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int Length;
        public nint Data;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, nint description, ref Blob entropy, nint reserved, nint prompt, uint flags, ref Blob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, nint description, ref Blob entropy, nint reserved, nint prompt, uint flags, ref Blob output);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LocalFree(nint memory);
}
