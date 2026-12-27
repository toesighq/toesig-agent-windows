using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Exam.Windows;

// The agent's own microphone and encoder, tried by hand (README.md). It names no device, writes no sound to a disk and prints counts alone;
// the one thing it ever writes is a tone it makes itself, with --tone.
[assembly: SupportedOSPlatform("windows")]

if (args is ["--play"])
{
    QuietTone.Play();
    return 0;
}

Console.WriteLine($"Windows {Environment.OSVersion.Version}, {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}");
string? noSound = MediaFoundationAac.Check();
Console.WriteLine(noSound is null ? "the encoder: takes the protocol's format, and its frames read as the relay reads them" : $"the encoder: {noSound}");
int? count = WasapiMicrophone.Count(out string? why);
Console.WriteLine(count is null ? $"microphones: could not be listed ({why})" : $"microphones Windows lists as active: {count}");

switch (args)
{
    case ["--tone", string path]:
        return Tone(path);
    case ["--real"]:
        return Real(control: false);
    case ["--real", "--control"]:
        return Real(control: true);
    case []:
        return noSound is null ? 0 : 1;
    default:
        Console.WriteLine("usage: listen-check [--tone <file> | --real [--control]]");
        return 2;
}

// The tests' fixture: the first four chunks of a tone, twelve whole frames each, as a listening's first second would be sent.
static int Tone(string path)
{
    const int FramesPerChunk = 12, Chunks = 4;
    using MediaFoundationAac encoder = MediaFoundationAac.Open(out string? why) ?? throw new InvalidOperationException(why);
    var frames = new List<byte[]>();
    int problems = 0;
    long at = 0;
    while (frames.Count < FramesPerChunk * Chunks)
    {
        short[] samples = new short[SoundFrames.SampleRate / 4];
        for (int i = 0; i < samples.Length; i++, at++)
        {
            samples[i] = ToneMicrophone.Sample(at);
        }

        encoder.Encode(samples, made =>
        {
            if (SoundFrames.Count(made, out string? problem) == 0)
            {
                Console.WriteLine($"a piece the encoder made does not read: {problem}");
                problems++;
                return;
            }

            while (!made.IsEmpty)
            {
                int length = SoundFrames.First(made, out _);
                frames.Add(made[..length].ToArray());
                made = made[length..];
            }
        });
    }

    string[] chunks = [.. Enumerable.Range(0, Chunks).Select(chunk => Convert.ToBase64String([.. frames.Skip(chunk * FramesPerChunk).Take(FramesPerChunk).SelectMany(frame => frame)]))];
    File.WriteAllText(path, JsonSerializer.Serialize(new { sampleRateHz = SoundFrames.SampleRate, toneHz = ToneMicrophone.Hertz, framesPerChunk = FramesPerChunk, chunks }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n");
    Console.WriteLine($"the tone: {Chunks} chunks of {FramesPerChunk} whole frames, {frames.Take(Chunks * FramesPerChunk).Sum(frame => frame.Length)} bytes, frames of {frames.Min(frame => frame.Length)} to {frames.Max(frame => frame.Length)} bytes");
    return problems == 0 ? 0 : 1;
}

// The real microphone for three seconds, while a very quiet tone plays on this computer: how much came, whether it was silence, whether it
// encodes, and whether the tone got quieter. With --control the microphone is then opened as a call as well, which Windows answers by
// turning other sound down, so the measure is seen to notice.
static int Real(bool control)
{
    using var player = new QuietTone();
    Console.WriteLine($"the tone plays through: {player.Kind}; Windows' own setting for calls: {QuietTone.DuckingPreference()}");
    Thread.Sleep(1_200);
    double before = player.Level(TimeSpan.FromSeconds(1));

    long samples = 0;
    int packets = 0, frames = 0;
    bool sound = false;
    string? problem = null, failed = null;
    double during = 0;
    TimeSpan opening = default, closing = default;
    var thread = new Thread(() =>
    {
        var microphone = new WasapiMicrophone();
        MediaFoundationAac? encoder = null;
        try
        {
            encoder = MediaFoundationAac.Open(out string? wrong) ?? throw new MicrophoneFailedException(wrong ?? "no encoder");
            var clock = Stopwatch.StartNew();
            microphone.Open();
            opening = clock.Elapsed;
            clock.Restart();
            while (clock.Elapsed < TimeSpan.FromSeconds(3))
            {
                Thread.Sleep(100);
                packets += microphone.Read(heard =>
                {
                    samples += heard.Length;
                    sound |= heard.ContainsAnyExcept((short)0);
                    encoder.Encode(heard, made =>
                    {
                        frames += SoundFrames.Count(made, out string? wrong);
                        problem ??= wrong;
                    });
                });
            }
        }
        catch (MicrophoneFailedException failure)
        {
            failed = failure.Message;
        }
        finally
        {
            var clock = Stopwatch.StartNew();
            microphone.Close();
            closing = clock.Elapsed;
            encoder?.Dispose();
        }
    });
    thread.Start();
    Thread.Sleep(1_800);
    during = player.Level(TimeSpan.FromSeconds(1));
    thread.Join();
    double after = player.Level(TimeSpan.FromSeconds(1));

    Console.WriteLine(failed is null
        ? $"the microphone: opened in {opening.TotalMilliseconds:F0} ms, {samples} samples in {packets} packets over 3 s, {(sound ? "not silence" : "all of them zero")}, {frames} whole frames{(problem is null ? "" : $", and one that does not read ({problem})")}, let go in {closing.TotalMilliseconds:F0} ms"
        : $"the microphone: {failed}");
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"the tone: {before:F1} dB before, {during:F1} dB while the microphone was open, {after:F1} dB after: {(before - during > 1 ? "IT GOT QUIETER" : "it did not get quieter")}"));

    if (control)
    {
        double called = player.DuringACall(TimeSpan.FromSeconds(3));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"the control, a microphone opened as a call: {called:F1} dB: {(after - called > 1 ? "the measure notices" : "no change, so this computer is not set to turn other sound down for a call, or the measure is blind")}"));
    }

    return failed is null && frames > 0 && problem is null ? 0 : 1;
}
