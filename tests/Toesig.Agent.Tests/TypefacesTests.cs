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

        // Loaded afresh from the program, with this test's own log: the process's faces may already have been loaded by another suite's
        // window with a log that keeps nothing, which would let "nothing said" pass whatever was said.
        var said = new List<string>();
        using (Typefaces fresh = Typefaces.FromProgram(said.Add))
        {
            h.Expect(fresh.Complete && fresh.Sans?.Name == "Plus Jakarta Sans" && fresh.Mono?.Name == "JetBrains Mono" && said.Count == 0, "both faces load from the program, nothing said");
        }

        Typefaces faces = Typefaces.ForProcess(_ => { });
        h.Expect(faces.Complete && ReferenceEquals(faces, Typefaces.ForProcess(_ => { })), "and the process's are registered once, by whichever window asks first");
        h.Expect(Digest(Typefaces.SansResource) == Typefaces.SansDigest && Digest(Typefaces.MonoResource) == Typefaces.MonoDigest, "the files compiled in are the ones whose digests are compiled in");
        h.Expect(Typefaces.SansDigest == "3c9102733d96af218ea12aab89fd2c04a6d3c2bee9acf37057fc9b29139b451b" && Typefaces.MonoDigest == "662a196d58f1183bf2d77428b6d5283fe3f45161ab021bea4036bc98e5cac016", "and the digests are pinned here to those recorded when the Mac's files were copied in, so a file changed along with its digest fails here too; that they equal the Mac's own is checked in the private record, which can see both");
        using (Font sansFace = faces.SansFont(11.25f), segoe = Typefaces.SystemSansFont(11.25f))
        {
            h.Expect(Typefaces.Covers(sansFace, "Toesig captures this computer's screen.") && !Typefaces.Covers(sansFace, "Toesig i \u1E13o\u1E13a") && Typefaces.Covers(segoe, "Toesig i \u1E13o\u1E13a") && !Typefaces.Covers(segoe, "\U0001D400"), "Windows is asked whether a face has each letter of a text: the sans has English and lacks Tshivenda's letters with a dot below, which Segoe UI has; a letter beyond the first plane counts as missing");
        }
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
            h.Expect(broken.Sans is null && broken.Mono?.Name == "JetBrains Mono" && title.FontFamily.Name == Typefaces.SystemSans && heard.Count == 1 && heard[0].Contains(reason, StringComparison.Ordinal) && reads == 2, $"the sans {what}: refused before Windows reads it, said and drawn in Segoe UI, while the mono still loads, each file read once");
        }

        var fine = new List<string>();
        int each = 0;
        using (Typefaces again = Typefaces.From(name => { each++; return name == Typefaces.SansResource ? sans : mono; }, fine.Add))
        {
            h.Expect(again.Complete && each == 2 && fine.Count == 0, $"the bytes registered are the bytes checked: each face's resource is read once, and never again for Windows (complete {again.Complete}, read {each}, said: {string.Join(" | ", fine)})");
        }

        using (Typefaces thrown = Typefaces.From(_ => throw new IOException("planted"), fine.Add))
        {
            h.Expect(!thrown.Complete && fine.Count == 2, $"a resource that cannot be read is said and costs only its face, never the window (said: {string.Join(" | ", fine)})");
        }

        string root = Repository.Root();
        string folder = Path.Combine(root, "src", "Toesig.Agent.Surfaces", "Fonts");
        string notice = File.ReadAllText(Path.Combine(folder, "README.md"));
        string[] listed = [.. Directory.EnumerateFiles(folder).Where(file => !file.EndsWith("README.md", StringComparison.Ordinal)).Select(file => $"{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)))}  {Path.GetFileName(file)}")];
        h.Expect(listed.Length == 4 && listed.All(line => notice.Contains(line, StringComparison.Ordinal)) && notice.Contains("tokotype/PlusJakartaSans", StringComparison.Ordinal) && notice.Contains("JetBrains/JetBrainsMono", StringComparison.Ordinal), "the folder's notice says where each file comes from and gives each file's digest as it is in the folder, so the notice and the files cannot drift apart (ADR-0086 decision 1)");

        h.Section("only the setup window, the chat panel, the exam's question and the notice of a withdrawn consent refer to the typefaces, never what guards the student (ADR-0086 decision 3 as amended, ADR-0094 decision 3)");
        string[] allowed = ["src/Toesig.Agent.Surfaces/Typefaces.cs", "src/Toesig.Agent.Surfaces/SetupWindow.cs", "src/Toesig.Agent.Surfaces/WindowsChatPanel.cs", "src/Toesig.Agent.Surfaces/WindowsExamQuestion.cs", "src/Toesig.Agent.Surfaces/WindowsWithdrawalNotice.cs"];
        string[] referring = [.. Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file).Contains("Typefaces", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))];
        h.Expect(referring.Length > 0 && referring.All(allowed.Contains), "the typefaces are referred to only by their own file, the setup window, the chat panel, the exam's question and the notice of a withdrawn consent" + (referring.All(allowed.Contains) ? "" : ": " + string.Join(", ", referring.Except(allowed))));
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
