using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Toesig.Agent.Core.Diagnostics;

namespace Toesig.Agent.Core.Enrolment;

/// <summary>
/// The device credential (ADR-0032), kept with DPAPI for the current user and bound to the server it was enrolled with (ADR-0078).
/// Only the protected blob is kept, never the secret itself. What is protected is the server's origin with the secret, and the origin
/// is also DPAPI's extra entropy, so the blob opens only for the origin it was saved for: asked for any other, the store gives nothing.
/// A new credential replaces the old one whole, through a file of its own beside it. A blob that will not open is no credential at
/// all: never thrown, and logged by its kind, never its contents.
/// </summary>
public sealed class CredentialStore(string path, Action<string>? log = null)
{
    // The record's own format: a version, then the origin and the secret, each after its length.
    private const byte Format = 1;

    // CRYPTPROTECT_UI_FORBIDDEN: never ask the user anything.
    private const uint UiForbidden = 0x1;

    /// <summary>Where the agent keeps its credential: credential in its own folder, which uninstall removes (ADR-0072).</summary>
    public static string DefaultPath => System.IO.Path.Combine(AgentLog.Folder, "credential");

    public string Path { get; } = path;

    /// <summary>Keeps the credential for this server, whole or not at all, replacing any earlier one.</summary>
    public void Save(string origin, ReadOnlySpan<byte> secret)
    {
        byte[] originBytes = Encoding.UTF8.GetBytes(origin);
        byte[] record = new byte[1 + 4 + originBytes.Length + 4 + secret.Length];
        try
        {
            record[0] = Format;
            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(1), originBytes.Length);
            originBytes.CopyTo(record, 5);
            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(5 + originBytes.Length), secret.Length);
            secret.CopyTo(record.AsSpan(9 + originBytes.Length));
            byte[] blob = Protect(record, originBytes);

            SweepLeftovers();
            string kept = $"{Path}.{Guid.NewGuid():N}.new";
            using (var file = new FileStream(kept, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(blob);
                file.Flush(flushToDisk: true);
            }

            // A rename over the old blob: the old one or the new one is kept, never half of either, and the old one is gone after.
            File.Move(kept, Path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(record);
        }
    }

    /// <summary>The credential kept for this server, or null when there is none, it is for another server, or it will not open.</summary>
    public byte[]? Load(string origin)
    {
        byte[] blob;
        try
        {
            blob = File.ReadAllBytes(Path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"the kept credential could not be read ({error.GetType().Name}), so there is none");
            return null;
        }

        byte[]? secret = Opens(blob, origin);
        if (secret is null)
        {
            log?.Invoke("the kept credential is not for this server, or will not open, so there is none");
        }

        return secret;
    }

    /// <summary>The secret this blob holds for this origin; null when it is for another origin, or will not open.</summary>
    public static byte[]? Opens(byte[] blob, string origin)
    {
        ArgumentNullException.ThrowIfNull(blob);
        byte[] originBytes = Encoding.UTF8.GetBytes(origin);
        if (Unprotect(blob, originBytes) is not { } record)
        {
            return null;
        }

        try
        {
            if (record.Length < 9 || record[0] != Format)
            {
                return null;
            }

            int originLength = BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(1));
            if (originLength < 0 || originLength > record.Length - 9 || !record.AsSpan(5, originLength).SequenceEqual(originBytes))
            {
                return null;
            }

            int secretLength = BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(5 + originLength));
            return secretLength >= 0 && secretLength == record.Length - 9 - originLength ? record.AsSpan(9 + originLength, secretLength).ToArray() : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(record);
        }
    }

    // A save that stopped before its rename leaves a protected blob beside the credential, never the secret; the next save clears it.
    private void SweepLeftovers()
    {
        string folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!;
        string prefix = System.IO.Path.GetFileName(Path) + ".";
        foreach (string leftover in Directory.EnumerateFiles(folder, prefix + "*.new"))
        {
            string name = System.IO.Path.GetFileName(leftover);
            if (name.Length == prefix.Length + 32 + ".new".Length && Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _))
            {
                File.Delete(leftover);
            }
        }
    }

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
                throw new CryptographicException($"DPAPI would not protect the credential (Windows error {Marshal.GetLastPInvokeError()})");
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

    private static byte[]? Unprotect(byte[] blob, byte[] entropy)
    {
        GCHandle pinnedBlob = GCHandle.Alloc(blob, GCHandleType.Pinned);
        GCHandle pinnedEntropy = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        var output = default(Blob);
        try
        {
            var input = new Blob { Length = blob.Length, Data = pinnedBlob.AddrOfPinnedObject() };
            var extra = new Blob { Length = entropy.Length, Data = pinnedEntropy.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref input, 0, ref extra, 0, 0, UiForbidden, ref output))
            {
                return null;
            }

            byte[] record = new byte[output.Length];
            Marshal.Copy(output.Data, record, 0, output.Length);
            return record;
        }
        finally
        {
            pinnedBlob.Free();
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
