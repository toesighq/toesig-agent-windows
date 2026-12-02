using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace Toesig.Agent.Tests;

/// <summary>
/// DPAPI for the current user, called by the tests themselves apart from the code under test: to open what the store kept, to make
/// records the store must refuse and to read what a blob's header says about how it was made.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class IndependentDpapi
{
    // CRYPTPROTECT_UI_FORBIDDEN: never ask the user anything.
    private const uint UiForbidden = 0x1;

    /// <summary>CRYPTPROTECT_LOCAL_MACHINE, as a blob's header records it.</summary>
    public const uint LocalMachine = 0x4;

    /// <summary>The provider every DPAPI blob names in its header.</summary>
    public static readonly Guid Provider = new("df9d8cd0-1501-11d1-8c7a-00c04fc297eb");

    public static byte[]? Unprotect(byte[] blob, byte[] entropy) => Call(blob, entropy, protect: false);

    public static byte[] Protect(byte[] data, byte[] entropy) => Call(data, entropy, protect: true) ?? throw new InvalidOperationException("DPAPI would not protect the test's record");

    /// <summary>
    /// What a blob's header says (version 4 bytes, provider 16, master key version 4, master key 16, flags 4): its version, provider,
    /// master key and flags; null when it is too short to have one.
    /// </summary>
    public static (uint Version, Guid Provider, Guid MasterKey, uint Flags)? Header(ReadOnlySpan<byte> blob) =>
        blob.Length < 44
            ? null
            : (BinaryPrimitives.ReadUInt32LittleEndian(blob), new Guid(blob.Slice(4, 16)), new Guid(blob.Slice(24, 16)), BinaryPrimitives.ReadUInt32LittleEndian(blob[40..]));

    /// <summary>
    /// Whether this master key is one of the current user's own, kept in their profile, as no machine key is. It assumes an ordinary
    /// profile, as a person's and CI's runner account have: a test run as SYSTEM, or with its roaming folder moved, would fail here
    /// without the store having done anything wrong.
    /// </summary>
    public static bool IsThisUsersKey(Guid masterKey)
    {
        string? sid = WindowsIdentity.GetCurrent().User?.Value;
        return sid is not null && File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Protect", sid, masterKey.ToString("D")));
    }

    private static byte[]? Call(byte[] data, byte[] entropy, bool protect)
    {
        var output = new Blob();
        GCHandle pinnedInput = GCHandle.Alloc(data, GCHandleType.Pinned);
        GCHandle pinnedExtra = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        try
        {
            var input = new Blob { Length = data.Length, Data = pinnedInput.AddrOfPinnedObject() };
            var extra = new Blob { Length = entropy.Length, Data = pinnedExtra.AddrOfPinnedObject() };
            bool done = protect
                ? CryptProtectData(ref input, 0, ref extra, 0, 0, UiForbidden, ref output)
                : CryptUnprotectData(ref input, 0, ref extra, 0, 0, UiForbidden, ref output);
            if (!done)
            {
                return null;
            }

            byte[] result = new byte[output.Length];
            Marshal.Copy(output.Data, result, 0, output.Length);
            return result;
        }
        finally
        {
            pinnedInput.Free();
            pinnedExtra.Free();
            if (output.Data != 0)
            {
                _ = LocalFree(output.Data);
            }
        }
    }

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
