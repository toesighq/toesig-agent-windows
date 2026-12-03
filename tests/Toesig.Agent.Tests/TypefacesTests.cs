using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// The website's two typefaces in the Windows agent (ADR-0086, as W18-S4-AC1, AC2, W18-S8-AC3 and W21-S4-AC1 on the Mac): the Mac's own
/// files compiled in, each checked by length, first bytes and the SHA-256 compiled in before Windows is asked to read it, and registered
/// from the very bytes checked, read once; registered for GDI as well as GDI+, so Windows' own text boxes draw in them; weights taken by the
/// named instance Windows presents; a face that cannot be loaded costing the window nothing but that face, its reason said; and only the
/// setup window and setup's mode referring to them, never anything that guards the student.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class TypefacesTests
{
    public static void Run(Harness h)
    {
        h.Section("the website's typefaces: the Mac's files, checked before Windows reads them, from the bytes checked (ADR-0086)");

        var said = new List<string>();
        Typefaces faces = Typefaces.ForProcess(said.Add);
        h.Expect(faces.Complete && faces.Sans?.Name == "Plus Jakarta Sans" && faces.Mono?.Name == "JetBrains Mono" && said.Count == 0, "both faces load from the program, nothing said");
        h.Expect(ReferenceEquals(faces, Typefaces.ForProcess(said.Add)), "and are registered once for the process, by whichever window asks first");
        h.Expect(Digest(Typefaces.SansResource) == Typefaces.SansDigest && Digest(Typefaces.MonoResource) == Typefaces.MonoDigest, "the files compiled in are the ones whose digests are compiled in");
        h.Expect(Typefaces.SansDigest == "3c9102733d96af218ea12aab89fd2c04a6d3c2bee9acf37057fc9b29139b451b" && Typefaces.MonoDigest == "662a196d58f1183bf2d77428b6d5283fe3f45161ab021bea4036bc98e5cac016", "and they are the Mac's files byte for byte, Plus Jakarta Sans 2.7.1 and JetBrains Mono 2.304");
        h.Expect(GdiFace("Plus Jakarta Sans") == "Plus Jakarta Sans" && GdiFace("JetBrains Mono") == "JetBrains Mono", "GDI draws in them too, so Windows' own text boxes do");

        using (Font semi = faces.SansFont(12, Typefaces.Weight.SemiBold), medium = faces.MonoFont(12, Typefaces.Weight.Medium), bold = faces.SansFont(12, Typefaces.Weight.Bold))
        {
            h.Expect(semi.FontFamily.Name == "Plus Jakarta Sans SemiBold" && !semi.Bold && medium.FontFamily.Name == "JetBrains Mono Medium" && bold.FontFamily.Name == "Plus Jakarta Sans" && bold.Bold, "a weight between Regular and Bold is the named instance Windows presents, never a weight Windows makes up; Bold is the family's own");
        }

        byte[] sans = Bytes(Typefaces.SansResource), mono = Bytes(Typefaces.MonoResource);
        byte[] changed = (byte[])sans.Clone();
        changed[^1] ^= 0xff;
        byte[] header = (byte[])sans.Clone();
        header[1] = 0x02;
        var cases = new (string What, byte[]? Sans, string Reason)[]
        {
            ("missing", null, "not in the program"),
            ("cut short", sans[..1024], "not a font's size"),
            ("not a TrueType font", header, "does not begin as a TrueType font"),
            ("one byte changed", changed, "digest is not the one compiled in"),
        };
        foreach ((string what, byte[]? given, string reason) in cases)
        {
            var heard = new List<string>();
            int reads = 0;
            byte[]? Resource(string name)
            {
                reads++;
                return name == Typefaces.SansResource ? given : mono;
            }

            using Typefaces broken = Typefaces.From(Resource, heard.Add);
            using Font title = broken.SansFont(12, Typefaces.Weight.Bold);
            h.Expect(broken.Sans is null && broken.Mono?.Name == "JetBrains Mono" && title.FontFamily.Name == Typefaces.SystemSans && heard.Count == 1 && heard[0].Contains(reason, StringComparison.Ordinal) && reads == 2, $"the sans {what}: refused before Windows reads it, said, and drawn in Segoe UI, while the mono still loads, each file read once");
        }

        var fine = new List<string>();
        int each = 0;
        using (Typefaces again = Typefaces.From(name => { each++; return name == Typefaces.SansResource ? sans : mono; }, fine.Add))
        {
            h.Expect(again.Complete && each == 2 && fine.Count == 0, "the bytes registered are the bytes checked: each face's resource is read once, and never again for Windows");
        }

        using (Typefaces thrown = Typefaces.From(_ => throw new IOException("planted"), fine.Add))
        {
            h.Expect(!thrown.Complete && fine.Count == 2, "a resource that cannot be read is said and costs only its face, never the window");
        }

        h.Section("only the setup window and the chat panel refer to the typefaces, never what guards the student (ADR-0086 decision 3)");
        string root = Repository.Root();
        string[] allowed = ["src/Toesig.Agent.Surfaces/Typefaces.cs", "src/Toesig.Agent.Surfaces/SetupWindow.cs", "src/Toesig.Agent.Surfaces/WindowsChatPanel.cs"];
        string[] referring = [.. Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file).Contains("Typefaces", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))];
        h.Expect(referring.Length > 0 && referring.All(allowed.Contains), "the typefaces are referred to only by their own file, the setup window and the chat panel" + (referring.All(allowed.Contains) ? "" : ": " + string.Join(", ", referring.Except(allowed))));
        string indicator = File.ReadAllText(Path.Combine(root, "src", "Toesig.Agent.Surfaces", "WindowsIndicator.cs"));
        h.Expect(!indicator.Contains("Jakarta", StringComparison.Ordinal) && !indicator.Contains("JetBrains", StringComparison.Ordinal) && indicator.Contains("\"Segoe UI\"", StringComparison.Ordinal), "the indicator and the banner draw in the system's face alone, the strictest failure budget in the product (CLAUDE.md section 8)");
    }

    private static byte[] Bytes(string resource)
    {
        using Stream stream = typeof(Typefaces).Assembly.GetManifestResourceStream(resource) ?? throw new InvalidOperationException(resource + " is not compiled in");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static string Digest(string resource) => Convert.ToHexStringLower(SHA256.HashData(Bytes(resource)));

    // The face GDI really selects for a name, read back from a device context with nothing drawn on the screen.
    private static string GdiFace(string name)
    {
        IntPtr dc = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
        IntPtr font = NativeMethods.CreateFontW(-28, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, name);
        try
        {
            IntPtr old = NativeMethods.SelectObject(dc, font);
            char[] face = new char[64];
            int length = NativeMethods.GetTextFaceW(dc, face.Length, face);
            _ = NativeMethods.SelectObject(dc, old);
            return length > 1 ? new string(face, 0, length - 1) : "";
        }
        finally
        {
            _ = NativeMethods.DeleteObject(font);
            _ = NativeMethods.DeleteDC(dc);
        }
    }

    private static class NativeMethods
    {
        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr dc);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr dc, IntPtr gdiObject);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetTextFaceW(IntPtr dc, int count, [Out] char[] face);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteObject(IntPtr gdiObject);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteDC(IntPtr dc);
    }
}
