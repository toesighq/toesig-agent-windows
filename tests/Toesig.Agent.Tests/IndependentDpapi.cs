using System.Runtime.InteropServices;

namespace Toesig.Agent.Tests;

/// <summary>DPAPI's unprotect for the current user, called by the tests themselves, apart from the code under test.</summary>
internal static class IndependentDpapi
{
    // CRYPTPROTECT_UI_FORBIDDEN: never ask the user anything.
    private const uint UiForbidden = 0x1;

    public static byte[]? Unprotect(byte[] blob, byte[] entropy)
    {
        var input = new Blob();
        var extra = new Blob();
        var output = new Blob();
        GCHandle pinnedInput = GCHandle.Alloc(blob, GCHandleType.Pinned);
        GCHandle pinnedExtra = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        try
        {
            input.Length = blob.Length;
            input.Data = pinnedInput.AddrOfPinnedObject();
            extra.Length = entropy.Length;
            extra.Data = pinnedExtra.AddrOfPinnedObject();
            if (!CryptUnprotectData(ref input, 0, ref extra, 0, 0, UiForbidden, ref output))
            {
                return null;
            }

            byte[] plain = new byte[output.Length];
            Marshal.Copy(output.Data, plain, 0, output.Length);
            return plain;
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
    private static extern bool CryptUnprotectData(ref Blob input, nint description, ref Blob entropy, nint reserved, nint prompt, uint flags, ref Blob output);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LocalFree(nint memory);
}
