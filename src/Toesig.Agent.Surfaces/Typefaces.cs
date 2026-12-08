using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// The website's two typefaces, for the setup window, the chat panel, the exam's question and the notice of a withdrawn consent and nothing
/// else (ADR-0086 and its amendment of 2026-12-08; TypefacesTests holds the list): the Mac's own files, embedded in this
/// library. Each is read once into memory; its length, its first four bytes and its SHA-256 are checked against what is compiled in here;
/// and those very bytes are registered for this process, with GDI (which Windows' own text boxes draw with) and GDI+ (which Windows Forms
/// draws everything else with). Nothing is read from a file, so nothing can change between the check and the use. It never throws: a face
/// that cannot be loaded is absent, the window draws that face in the system's instead, and the reason goes to the log. The faces are
/// registered once for the process, by the first window that asks; the indicator, the banner and the notification-area icon never ask.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class Typefaces : IDisposable
{
    /// <summary>The sans, Plus Jakarta Sans 2.7.1 (variable), and its SHA-256: the Mac's file, byte for byte.</summary>
    internal const string SansResource = "Toesig.Agent.Surfaces.Fonts.PlusJakartaSans-Variable.ttf";

    internal const string SansDigest = "3c9102733d96af218ea12aab89fd2c04a6d3c2bee9acf37057fc9b29139b451b";

    /// <summary>The mono, JetBrains Mono 2.304 (variable), and its SHA-256: the Mac's file, byte for byte.</summary>
    internal const string MonoResource = "Toesig.Agent.Surfaces.Fonts.JetBrainsMono-Variable.ttf";

    internal const string MonoDigest = "662a196d58f1183bf2d77428b6d5283fe3f45161ab021bea4036bc98e5cac016";

    /// <summary>What each face falls back to: Windows' own interface and monospace faces.</summary>
    internal const string SystemSans = "Segoe UI";

    internal const string SystemMono = "Consolas";

    private const int SmallestFont = 16 * 1024;
    private const int LargestFont = 4 * 1024 * 1024;

    private static readonly object _gate = new();
    private static Typefaces? _loaded;

    // GDI+ reads a font from memory for as long as the collection lives and never copies it, so the bytes and the collection are kept for
    // the life of the process, as the faces are.
    private readonly PrivateFontCollection _collection = new();
    private readonly List<(IntPtr Memory, IntPtr Registration)> _held = [];
    private bool _disposed;

    private Typefaces(Func<string, byte[]?> resource, Action<string> log)
    {
        Sans = Register(resource, SansResource, SansDigest, "Plus Jakarta Sans", log);
        Mono = Register(resource, MonoResource, MonoDigest, "JetBrains Mono", log);
    }

    /// <summary>The sans's family, or null if it could not be loaded.</summary>
    public FontFamily? Sans { get; }

    /// <summary>The mono's family, or null if it could not be loaded.</summary>
    public FontFamily? Mono { get; }

    /// <summary>
    /// The faces for this process, registered the first time any window asks and never again. <paramref name="log"/> hears why a face could
    /// not be loaded; nothing is said when both load.
    /// </summary>
    public static Typefaces ForProcess(Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(log);
        lock (_gate)
        {
            return _loaded ??= new Typefaces(ReadEmbedded, log);
        }
    }

    /// <summary>The faces from resources given by the tests, never registered for the whole process.</summary>
    internal static Typefaces From(Func<string, byte[]?> resource, Action<string> log) => new(resource, log);

    /// <summary>The faces from the program's own resources as the process's are loaded, but an instance of the tests' own, for its log.</summary>
    internal static Typefaces FromProgram(Action<string> log) => new(ReadEmbedded, log);

    /// <summary>
    /// The sans at <paramref name="size"/> points: Regular and Bold by the family's own style, SemiBold by the named instance Windows
    /// presents (never a weight it would make bold itself); Segoe UI when the face is absent.
    /// </summary>
    public Font SansFont(float size, Weight weight = Weight.Regular) => Pick(Sans, "Plus Jakarta Sans", SystemSans, size, weight);

    /// <summary>The mono at <paramref name="size"/> points, as <see cref="SansFont"/>; Consolas when the face is absent.</summary>
    public Font MonoFont(float size, Weight weight = Weight.Regular) => Pick(Mono, "JetBrains Mono", SystemMono, size, weight);

    /// <summary>Whether both faces loaded, for the tests.</summary>
    internal bool Complete => Sans is not null && Mono is not null;

    /// <summary>
    /// Takes the faces away again: for the tests' own instances. The process's faces, from <see cref="ForProcess"/>, live as long as the
    /// process does and are never disposed, since a window may draw with them at any moment.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed || ReferenceEquals(this, _loaded))
            {
                return;
            }

            _disposed = true;
            _collection.Dispose();
            foreach ((IntPtr memory, IntPtr registration) in _held)
            {
                _ = NativeMethods.RemoveFontMemResourceEx(registration);
                Marshal.FreeCoTaskMem(memory);
            }

            _held.Clear();
        }
    }

    /// <summary>The system's sans, Segoe UI, at <paramref name="size"/> points: the face a window uses when the website's is absent.</summary>
    public static Font SystemSansFont(float size, Weight weight = Weight.Regular) => System(SystemSans, size, weight);

    /// <summary>The system's monospace, Consolas, at <paramref name="size"/> points.</summary>
    public static Font SystemMonoFont(float size, Weight weight = Weight.Regular) => System(SystemMono, size, weight);

    private static Font System(string name, float size, Weight weight) =>
        new(name, size, weight is Weight.Bold or Weight.SemiBold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);

    private Font Pick(FontFamily? family, string name, string fallback, float size, Weight weight)
    {
        if (family is not null)
        {
            try
            {
                // Medium and SemiBold by the named instance Windows presents; if it did not present one, the family's own Regular or Bold,
                // never a weight Windows would make up.
                string instance = weight == Weight.Medium ? name + " Medium" : name + " SemiBold";
                FontFamily? named = weight is Weight.Medium or Weight.SemiBold ? Array.Find(_collection.Families, f => f.Name == instance) : null;
                return named is not null
                    ? new Font(named, size, FontStyle.Regular, GraphicsUnit.Point)
                    : new Font(family, size, weight is Weight.Bold or Weight.SemiBold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            }
            catch (Exception error) when (error is ArgumentException or ExternalException or InvalidOperationException)
            {
                // A style the face turned out not to offer: the system's face, as for a face that never loaded.
            }
        }

        return System(fallback, size, weight);
    }

    /// <summary>
    /// Whether <paramref name="font"/> has a glyph of its own for every character of <paramref name="text"/> that is drawn, as Windows' text
    /// boxes draw it. A text box draws a missing letter as a box rather than borrowing another face's, so a window shows such a text in the
    /// system's face instead (Plus Jakarta Sans has no Tshivenda letters with a dot or a line below). A character outside the first plane
    /// cannot be asked about this way, and counts as missing.
    /// </summary>
    public static bool Covers(Font font, string text)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(text);
        if (text.Any(char.IsSurrogate))
        {
            return false;
        }

        char[] drawn = [.. text.Where(c => !char.IsWhiteSpace(c) && char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format)).Distinct()];
        if (drawn.Length == 0)
        {
            return true;
        }

        using var screen = Graphics.FromHwnd(IntPtr.Zero);
        IntPtr dc = screen.GetHdc();
        IntPtr face = font.ToHfont();
        try
        {
            IntPtr was = NativeMethods.SelectObject(dc, face);
            var glyphs = new ushort[drawn.Length];
            uint answered = NativeMethods.GetGlyphIndicesW(dc, new string(drawn), drawn.Length, glyphs, NativeMethods.MarkMissingGlyphs);
            _ = NativeMethods.SelectObject(dc, was);
            return answered == drawn.Length && Array.TrueForAll(glyphs, glyph => glyph != NativeMethods.MissingGlyph);
        }
        finally
        {
            _ = NativeMethods.DeleteObject(face);
            screen.ReleaseHdc(dc);
        }
    }

    private FontFamily? Register(Func<string, byte[]?> resource, string name, string digest, string family, Action<string> log)
    {
        byte[]? bytes;
        try
        {
            bytes = resource(name);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException or NotSupportedException)
        {
            log($"the typeface {family} could not be read ({error.GetType().Name}); its windows use {(family.StartsWith("JetBrains", StringComparison.Ordinal) ? SystemMono : SystemSans)}");
            return null;
        }

        string? refused = bytes is null ? "it is not in the program"
            : bytes.Length is < SmallestFont or > LargestFont ? $"it is {bytes.Length} bytes, not a font's size"
            : bytes[0] != 0x00 || bytes[1] != 0x01 || bytes[2] != 0x00 || bytes[3] != 0x00 ? "it does not begin as a TrueType font does"
            : !CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), Convert.FromHexString(digest)) ? "its digest is not the one compiled in"
            : null;
        if (refused is not null)
        {
            log($"the typeface {family} was not loaded: {refused}");
            return null;
        }

        // The very bytes checked above, copied once into memory that is never freed (GDI+ reads from it for as long as the collection
        // lives), then registered with GDI too, privately for this process: Windows copies them for GDI.
        IntPtr memory = Marshal.AllocCoTaskMem(bytes!.Length);
        Marshal.Copy(bytes, 0, memory, bytes.Length);
        IntPtr registration = NativeMethods.AddFontMemResourceEx(memory, (uint)bytes.Length, IntPtr.Zero, out uint added);
        if (registration == IntPtr.Zero || added == 0)
        {
            log($"the typeface {family} was not loaded: Windows refused it for its text boxes");
            Marshal.FreeCoTaskMem(memory);
            return null;
        }

        _held.Add((memory, registration));
        try
        {
            _collection.AddMemoryFont(memory, bytes.Length);
        }
        catch (Exception error) when (error is ArgumentException or ExternalException or IOException or InvalidOperationException or OutOfMemoryException)
        {
            // GDI+ says a font it cannot read in several ways, out of memory among them, which here means nothing about memory.
            log($"the typeface {family} was not loaded: Windows refused it ({error.GetType().Name})");
            return null;
        }

        FontFamily? found = Array.Find(_collection.Families, f => f.Name == family);
        if (found is null)
        {
            log($"the typeface {family} was not loaded: Windows read the file but did not name the family");
        }

        return found;
    }

    private static byte[]? ReadEmbedded(string name)
    {
        using Stream? stream = typeof(Typefaces).Assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            return null;
        }

        if (stream.Length is < SmallestFont or > LargestFont)
        {
            return [];
        }

        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>The weights the windows use.</summary>
    internal enum Weight
    {
        Regular,
        Medium,
        SemiBold,
        Bold,
    }

    private static class NativeMethods
    {
        public const uint MarkMissingGlyphs = 1;
        public const ushort MissingGlyph = 0xFFFF;

        [DllImport("gdi32.dll")]
        public static extern IntPtr AddFontMemResourceEx(IntPtr font, uint length, IntPtr reserved, out uint fonts);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern uint GetGlyphIndicesW(IntPtr dc, string text, int count, [Out] ushort[] glyphs, uint flags);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr dc, IntPtr item);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteObject(IntPtr item);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool RemoveFontMemResourceEx(IntPtr registration);
    }
}
