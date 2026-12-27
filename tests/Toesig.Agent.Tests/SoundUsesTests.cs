using System.Text.RegularExpressions;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W57-S4-AC3) The sound of a child's room is read, encoded, sent and thrown away, and nothing else is ever done with it: nothing looks at
/// it, measures it, transcribes it or keeps it. A check over the agent's own source: the files that touch a sound at all are listed, and in
/// each every line that names a buffer of sound is one of the lines below, read one at a time and agreed to. Any other use, or any other
/// file, fails here until somebody adds it to the list and says why; planted ones do. That no device is named is held the same way.
/// </summary>
internal static class SoundUsesTests
{
    // Each file that touches a sound, the names its buffers go by, and every line that may name one, as written but for its spacing, its
    // strings and its comments.
    private static readonly (string File, string Buffers, string[] Lines)[] _uses =
    [
        // The microphone's own thread: taken from the device, given to the encoder or thrown away, queued, framed for the relay and sent.
        ("ExamMicrophone.cs", "heard|samples|waiting|made|chunk|frame",
        [
            "var heard = new List<short>(SoundFrames.SampleRate);",
            "var waiting = new SoundBacklog();",
            "heard.Clear();",
            "if (source.Read(samples => heard.AddRange(samples)) > 0)",
            "waiting.Clear();",
            "encoder.Encode(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(heard), made => unreadable ??= waiting.Add(made));",
            "if (!Asked && Volatile.Read(ref _sending) < MostSending && waiting.Take() is { } chunk)",
            "Send(identity, chunk);",
            "private void Send(FrameIdentity identity, byte[] chunk)",
            "if (FrameEnvelope.Encode(FrameKind.Audio, identity, 0, sequence, microphone._time.GetUtcNow().ToUnixTimeMilliseconds(), true, 0, chunk) is not { } frame || microphone._sink() is not { } sink)",
            "sending = sink.SendFrameAsync(frame);",

            // Said in the log, in which there is no sound: the word is in the sentence.
            "microphone._log($\"the sound cannot be made on this Windows: {none ?? \"\"}\");",
        ]),

        // Windows' packet handed over as it is, or silence of the program's own where Windows marks it silent, and given back.
        ("WasapiMicrophone.cs", "heard|data|_silence|silence",
        [
            "private short[] _silence = [];",
            "public int Read(SoundHeard heard)",
            "return Drain(_capture, ref _silence, heard);",
            "internal static int Drain(IntPtr capture, ref short[] silence, SoundHeard heard)",
            "ArgumentNullException.ThrowIfNull(heard);",
            "byte* data;",
            "int taken = ((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, ulong*, ulong*, int>)Com.Slot(capture, 3))(capture, &data, &frames, &flags, null, null);",
            "if (silence.Length < frames)",
            "silence = new short[frames];",
            "heard(silence.AsSpan(0, (int)frames));",
            "heard(new ReadOnlySpan<short>(data, (int)frames));",
        ]),

        // Samples copied into Windows' encoder, and what it made handed on; at the agent's start, a quarter of a second of silence of its own.
        ("MediaFoundationAac.cs", "samples|made|bytes|at",
        [
            "made =>",
            "int read = SoundFrames.Count(made, out string? wrong);",
            "public void Encode(ReadOnlySpan<short> samples, SoundMade made)",
            "ArgumentNullException.ThrowIfNull(made);",
            "if (samples.IsEmpty)",
            "Give(MemoryMarshal.AsBytes(samples), samples.Length);",
            "while (Collect(made))",
            "private void Give(ReadOnlySpan<byte> bytes, int samples)",
            "Com.Check(NativeMethods.MFCreateMemoryBuffer((uint)bytes.Length, &buffer), \"\");",
            "byte* at;",
            "if (most < bytes.Length)",
            "bytes.CopyTo(new Span<byte>(at, bytes.Length));",
            "_samples += samples;",
            "private bool Collect(SoundMade made)",
            "made(new ReadOnlySpan<byte>(at, (int)Math.Min(length, most)));",
            "Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Com.Slot(buffer, 3))(buffer, &at, &most, &current), \"\");",
            "Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Com.Slot(buffer, 6))(buffer, (uint)bytes.Length), \"\");",
            "Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Com.Slot(sample, 38))(sample, samples * HundredNanosecondsPerSecond / SoundFrames.SampleRate), \"\");",
            "Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Com.Slot(whole, 3))(whole, &at, &most, &length), \"\");",

            // The check at the start, over the program's own silence: why it failed.
            "return problem is not null ? $\"the encoder's frames do not read: {problem}\"\"the encoder made nothing\" : null;",
        ]),

        // The encoder's bytes cut into whole frames by their headers, which are not the sound, and kept until they are sent.
        ("SoundFrames.cs", "chunk|made|frame|_frames",
        [
            "public static int First(ReadOnlySpan<byte> chunk, out string? problem)",
            "if (chunk.Length < ShortestHeader)",
            "if (chunk[0] != 0xFF || (chunk[1] & 0xF6) != 0xF0)",
            "int header = (chunk[1] & 0x01) == 1 ? ShortestHeader : LongestHeader;",
            "if (((chunk[2] >> 6) & 0x03) != LowComplexity)",
            "if (((chunk[2] >> 2) & 0x0F) != RateIndex)",
            "if ((((chunk[2] & 0x01) << 2) | ((chunk[3] >> 6) & 0x03)) != Channels)",
            "int length = ((chunk[3] & 0x03) << 11) | (chunk[4] << 3) | ((chunk[5] >> 5) & 0x07);",
            "if (length > chunk.Length)",
            "public static int Count(ReadOnlySpan<byte> chunk, out string? problem)",
            "if (chunk.IsEmpty)",
            "while (!chunk.IsEmpty)",
            "int length = First(chunk, out problem);",
            "chunk = chunk[length..];",
            "private readonly Queue<byte[]> _frames = new();",
            "public string? Add(ReadOnlySpan<byte> made)",
            "if (SoundFrames.Count(made, out string? problem) == 0)",
            "while (!made.IsEmpty)",
            "int length = SoundFrames.First(made, out _);",
            "_frames.Enqueue(made[..length].ToArray());",
            "made = made[length..];",
            "while (Bytes > most && _frames.TryDequeue(out byte[]? oldest))",
            "if (_frames.Count == 0)",
            "byte[] chunk = new byte[Bytes];",
            "while (_frames.TryDequeue(out byte[]? frame))",
            "frame.CopyTo(chunk, at);",
            "at += frame.Length;",
            "return chunk;",
            "_frames.Clear();",
        ]),
    ];

    // Everything in the source that may speak of a microphone's sound by its type, so a use in a file nobody listed is found.
    private static readonly Regex _types = new(@"\b(SoundHeard|SoundMade|SoundBacklog|IMicrophoneSource|ISoundEncoder|WasapiMicrophone|MediaFoundationAac)\b");

    public static void Run(Harness h)
    {
        h.Section("the sound is read, encoded, sent and thrown away, and nothing else: every line of the agent's source that names a buffer of it is one that was agreed to (W57-S4-AC3, ADR-0009)");

        string source = Path.Combine(Repository.Root(), "src");
        string[] files = [.. Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories).Where(file => !file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))];
        string[] speak = [.. files.Where(file => _types.IsMatch(string.Join('\n', Code(File.ReadAllText(file))))).Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal)];
        h.Expect(speak.SequenceEqual(["ExamMicrophone.cs", "MediaFoundationAac.cs", "Program.cs", "Sound.cs", "SoundFrames.cs", "ThisComputersMicrophone.cs", "ToneMicrophone.cs", "WasapiMicrophone.cs", "WindowsExamMode.cs"]), "only the files that make the microphone, read it, encode it and frame it speak of its sound: " + string.Join(", ", speak));

        foreach ((string name, string buffers, string[] lines) in _uses)
        {
            string text = File.ReadAllText(files.Single(file => Path.GetFileName(file) == name));
            string[] others = Others(text, buffers, lines);
            h.Expect(others.Length == 0, $"{name}: nothing is done with a buffer of sound but what is on the list" + (others.Length > 0 ? ": " + string.Join(" | ", others) : ""));
            string[] gone = [.. lines.Where(line => !Code(text).Contains(line))];
            h.Expect(gone.Length == 0, $"{name}: and everything on the list is still there, so the check reads the file it says it does" + (gone.Length > 0 ? ": " + string.Join(" | ", gone) : ""));
        }

        // Planted: each a way the rule could be broken, put where the buffer is in hand.
        foreach ((string name, string after, string planted) in new (string, string, string)[]
        {
            ("ExamMicrophone.cs", "NoticeSight sight = microphone.Sight();", "microphone._log($\"{heard.Max()}\");"),
            ("ExamMicrophone.cs", "Send(identity, chunk);", "System.IO.File.AppendAllBytes(\"kept\", chunk);"),
            ("WasapiMicrophone.cs", "taking += frames;", "short first = *(short*)data;"),
            ("MediaFoundationAac.cs", "if (samples.IsEmpty)", "Loudest = Math.Max(Loudest, samples[0]);"),
            ("SoundFrames.cs", "int length = SoundFrames.First(made, out _);", "Kept.Add(made.ToArray());"),
        })
        {
            (_, string buffers, string[] lines) = _uses.Single(use => use.File == name);
            string text = File.ReadAllText(files.Single(file => Path.GetFileName(file) == name));
            string broken = text.Replace(after, after + "\n" + planted, StringComparison.Ordinal);
            h.Expect(broken != text && Others(broken, buffers, lines).Length == 1, $"planted in {name}, \"{planted}\" is caught");
        }

        string device = File.ReadAllText(files.Single(file => Path.GetFileName(file) == "WasapiMicrophone.cs"));
        h.Expect(!Named(device), "and Windows is never asked what a microphone is called or by what id it knows it, so no log and no message can say (D298)");
        h.Expect(Named(device + "\nCom.Slot(device, 4)") && Named(device + "\nCom.Slot(device, 5)"), "which a line asking for either would fail");
    }

    // A device's third slot opens it and its sixth gives its state; the two between give its properties, its name among them, and its id.
    private static bool Named(string text) => Regex.IsMatch(text, @"Com\.Slot\(\s*device\s*,\s*[45]\s*\)|PropertyStore|FriendlyName");

    // The lines that name a buffer and are not on the list.
    private static string[] Others(string text, string buffers, string[] lines)
    {
        var names = new Regex($@"(?<![\w.])({buffers})\b(?!\s*:)");
        return [.. Code(text).Where(line => names.IsMatch(line) && !lines.Contains(line))];
    }

    // A file's lines of code: no comments, no spacing at either end, and what is inside a plain string taken out.
    private static string[] Code(string text) =>
        [.. text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Select(line => Regex.Replace(line, "(?<!\\$)\"[^\"{]*\"", "\"\""))
            .Select(line => Regex.Replace(line, @"//.*$", "").Trim())
            .Where(line => line.Length > 0)];
}
