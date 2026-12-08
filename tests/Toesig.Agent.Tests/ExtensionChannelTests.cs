using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Toesig.Agent.Core.Extension;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S14-AC2) @ac(W35-S14-AC5) The local channel between the browser extension and the agent (ADR-0037, as W5-S1 and W2-S1-AC9 on
/// macOS): the browser's own framing, its length checked before anything is read; a pipe for this Windows user alone, every client asked
/// who it runs as, another user's process and a process Windows will not identify refused; the real bridge program copying frames both
/// ways without parsing them; and the native-messaging host registered for this user only, under each browser's own key, for the
/// extension's id alone, and removed again. The registration is written to a test's own key, never the browsers' real ones.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ExtensionChannelTests
{
    public static void Run(Harness h)
    {
        Framing(h);
        Pipe(h);
        Stalled(h);
        Registration(h);
        Bridge(h);
    }

    // @ac(W35-S22-AC10) A browser that stops reading is let go within the channel's patience, said in the log, and the other browser is
    // still reached, at once once it is gone (W26-S8-AC2): a write to a stalled peer never holds the agent for longer than that.
    private static void Stalled(Harness h)
    {
        h.Section("a browser that stops reading is let go within seconds, and the other browser is still reached (W35-S22-AC10, as W26-S8-AC2)");

        string name = "Toesig.Extension.Test." + Guid.NewGuid().ToString("N");
        var said = new List<string>();
        using var pipe = new ExtensionPipe(name, line =>
        {
            lock (said)
            {
                said.Add(line);
            }
        });
        pipe.Start();
        using var stalled = Connect(name);
        using var reading = Connect(name);
        h.Expect(Eventually.Reaches(() => pipe.Connected, 2), "two browsers hold the channel, one of which never reads");

        int frames = 0;
        using var stopReading = new CancellationTokenSource();
        Task drain = Task.Run(async () =>
        {
            try
            {
                while (await LocalFraming.ReadAsync(reading, stopReading.Token).ConfigureAwait(false) is not null)
                {
                    Interlocked.Increment(ref frames);
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // The reader stopped with the test.
            }
        });

        // Frames larger than the pipe's buffers on both sides, sent until the one that never reads is let go.
        byte[] large = new byte[32 * 1024];
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(30) && pipe.Connected == 2)
        {
            _ = pipe.SendAsync(large).GetAwaiter().GetResult();
        }

        watch.Stop();
        // A fixed bound, never the channel's own patience, which is what this holds to a few seconds.
        h.Expect(pipe.Connected == 1 && watch.Elapsed < TimeSpan.FromSeconds(10), $"the browser that stopped reading is let go within ten seconds ({watch.Elapsed.TotalSeconds:0.0} s, the channel's patience being {ExtensionPipe.SendPatience.TotalSeconds:0} s)");
        bool logged;
        lock (said)
        {
            logged = said.Any(line => line.Contains("stopped reading, so it was let go", StringComparison.Ordinal));
        }

        h.Expect(logged, "said in the log");

        // What it was sent before it stalled is still in its pipe; read past that, the connection's end comes from the agent's side.
        bool ended = false;
        var draining = Stopwatch.StartNew();
        byte[] drained = new byte[64 * 1024];
        try
        {
            while (!ended && draining.Elapsed < TimeSpan.FromSeconds(10))
            {
                ended = stalled.ReadAsync(drained).AsTask().WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult() == 0;
            }
        }
        catch (Exception error) when (error is IOException or TimeoutException)
        {
            ended = error is IOException;
        }

        h.Expect(ended, "and its connection closed by the agent: read past what it was sent, the pipe ends");
        int before = Volatile.Read(ref frames);
        var quick = Stopwatch.StartNew();
        bool sent = pipe.SendAsync(Encoding.UTF8.GetBytes("after")).GetAwaiter().GetResult();
        quick.Stop();
        h.Expect(before > 0, $"the other browser was reached while the first stalled ({before} frames)");
        h.Expect(sent && Eventually.Reaches(() => Volatile.Read(ref frames) > before ? 1 : 0, 1) && quick.Elapsed < TimeSpan.FromSeconds(1), $"and is reached at once now the stalled one is gone ({quick.Elapsed.TotalMilliseconds:0} ms)");
        stopReading.Cancel();
        _ = drain.Wait(TimeSpan.FromSeconds(5));
    }

    private static void Framing(Harness h)
    {
        h.Section("the browser's own framing, its length checked first (W35-S14-AC5)");

        byte[] payload = Encoding.UTF8.GetBytes("""{"type":"extensionHello"}""");
        byte[] frame = LocalFraming.Encode(payload);
        using var one = new MemoryStream([.. frame, .. frame]);
        h.Expect(LocalFraming.ReadAsync(one, default).GetAwaiter().GetResult()!.SequenceEqual(payload) && LocalFraming.ReadAsync(one, default).GetAwaiter().GetResult()!.SequenceEqual(payload) && LocalFraming.ReadAsync(one, default).GetAwaiter().GetResult() is null, "frames read back as they were written, and a clean end is the end");
        using var huge = new MemoryStream([0x01, 0x00, 0x00, 0x40]);
        string? why = null;
        try
        {
            _ = LocalFraming.ReadAsync(huge, default).GetAwaiter().GetResult();
        }
        catch (InvalidDataException error)
        {
            why = error.Message;
        }

        h.Expect(why is not null && why.Contains("over the", StringComparison.Ordinal) && huge.Position == 4, "a frame declaring a gigabyte is refused at its four bytes, for its length, before anything is read or made room for");
        using var cut = new MemoryStream([.. frame[..10]]);
        h.Expect(Throws<InvalidDataException>(() => LocalFraming.ReadAsync(cut, default).GetAwaiter().GetResult()), "and one that ends before its length, refused");
        h.Expect(Throws<ArgumentException>(() => LocalFraming.Encode(new byte[LocalFraming.MaximumFrameBytes + 1])), "nothing over 1 MiB is ever written");
    }

    private static void Pipe(Harness h)
    {
        h.Section("the pipe is this Windows user's alone, every client asked who it runs as (W35-S14-AC2, NC-12)");

        SecurityIdentifier self = PeerIdentity.Self;
        h.Expect(PeerIdentity.Of(Environment.ProcessId) == self, "Windows says who a process runs as: this one, this user");
        h.Expect(PeerIdentity.Of(4) is null || PeerIdentity.Of(4) != self, "and a process of Windows' own is never taken for this user");
        h.Expect(ExtensionPipe.NameFor(self).EndsWith(self.Value, StringComparison.Ordinal), "the pipe's name is this user's, so two users on one computer never share one");

        string name = "Toesig.Extension.Test." + Guid.NewGuid().ToString("N");
        var heard = new List<string>();
        using (var pipe = new ExtensionPipe(name, _ => { }))
        {
            pipe.Received += (_, frame) =>
            {
                lock (heard)
                {
                    heard.Add(Encoding.UTF8.GetString(frame));
                }
            };
            pipe.Start();
            using var client = Connect(name);
            client.Write(LocalFraming.Encode(Encoding.UTF8.GetBytes("""{"type":"extensionHello"}""")));
            client.Flush();
            h.Expect(Eventually.Reaches(() => Count(heard), 1) && heard[0] == """{"type":"extensionHello"}""", "a client that is this user's process is heard");
            h.Expect(pipe.SendAsync(Encoding.UTF8.GetBytes("""{"type":"policy"}""")).GetAwaiter().GetResult() && Read(client) is { } reply && Encoding.UTF8.GetString(reply) == """{"type":"policy"}""", "and the agent's frame reaches it");
            client.Write([0xFF, 0xFF, 0xFF, 0x7F]);
            client.Flush();
            h.Expect(Eventually.Reaches(() => Closed(client) ? 1 : 0, 1) && Count(heard) == 1, "a frame over the limit ends the connection, nothing of it heard");
        }

        Refused(h, "another user's process", _ => new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
        Refused(h, "a process Windows will not identify", _ => null);
        Several(h);
        Squatted(h);
    }

    private static void Several(Harness h)
    {
        string name = "Toesig.Extension.Test." + Guid.NewGuid().ToString("N");
        int heard = 0;
        using var pipe = new ExtensionPipe(name, _ => { });
        pipe.Received += (_, frame) =>
        {
            Interlocked.Increment(ref heard);
            if (Encoding.UTF8.GetString(frame) == "throw")
            {
                throw new InvalidOperationException("a handler that fails, as a test makes it");
            }
        };
        pipe.Start();
        using var chrome = Connect(name);
        using var edge = Connect(name);
        h.Expect(Eventually.Reaches(() => pipe.Connected, 2), "two browsers hold the channel at once, one for each");
        h.Expect(pipe.SendAsync(Encoding.UTF8.GetBytes("policy")).GetAwaiter().GetResult() && Read(chrome) is { } a && Read(edge) is { } b && a.SequenceEqual(b), "and the agent's frame reaches each of them");
        chrome.Write(LocalFraming.Encode(Encoding.UTF8.GetBytes("throw")));
        chrome.Flush();
        h.Expect(Eventually.Reaches(() => Closed(chrome) ? 1 : 0, 1) && Eventually.Reaches(() => pipe.Connected == 1 ? 1 : 0, 1), "a handler that fails ends that browser's connection only");
        edge.Write(LocalFraming.Encode(Encoding.UTF8.GetBytes("still here")));
        edge.Flush();
        using var again = Connect(name);
        h.Expect(Eventually.Reaches(() => heard, 2) && Eventually.Reaches(() => pipe.Connected, 2), "and the other is still heard, and a new one still let in: the channel goes on");
    }

    private static void Squatted(Harness h)
    {
        string name = "Toesig.Extension.Test." + Guid.NewGuid().ToString("N");
        var said = new List<string>();
        var squatter = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
        using var pipe = new ExtensionPipe(name, line =>
        {
            lock (said)
            {
                said.Add(line);
            }
        });
        pipe.Start();
        h.Expect(Eventually.Reaches(() => Count(said), 1) && said[0].Contains("could not listen", StringComparison.Ordinal), "a name already held (as another program could take it) is said, never a channel silently dead");
        squatter.Dispose();
        var heard = new List<string>();
        pipe.Received += (_, frame) =>
        {
            lock (heard)
            {
                heard.Add(Encoding.UTF8.GetString(frame));
            }
        };
        NamedPipeClientStream? late = null;
        h.Expect(Eventually.Reaches(() => (late ??= TryConnect(name)) is { } client && Send(client, "hello") ? 1 : 0, 1) && Eventually.Reaches(() => Count(heard), 1), "and once the name is free it is tried again and the channel listens");
        late?.Dispose();
    }

    private static void Refused(Harness h, string who, Func<int, SecurityIdentifier?> identify)
    {
        string name = "Toesig.Extension.Test." + Guid.NewGuid().ToString("N");
        var heard = new List<string>();
        using var pipe = new ExtensionPipe(name, _ => { }, identify);
        pipe.Received += (_, frame) =>
        {
            lock (heard)
            {
                heard.Add(Encoding.UTF8.GetString(frame));
            }
        };
        pipe.Start();
        using var client = Connect(name);
        try
        {
            client.Write(LocalFraming.Encode(Encoding.UTF8.GetBytes("""{"type":"extensionHello"}""")));
            client.Flush();
        }
        catch (IOException)
        {
            // Already gone, which is the refusal.
        }

        h.Expect(Eventually.Reaches(() => pipe.Refused, 1) && Count(heard) == 0 && !pipe.SendAsync([1]).GetAwaiter().GetResult(), $"{who} is refused: nothing it sends is heard, and nothing is sent to it");
    }

    private static void Registration(Harness h)
    {
        h.Section("the native-messaging host registered for this user only, for the extension alone, and removed (W35-S14-AC5)");

        string subkey = @"Software\ToesigTests\" + Guid.NewGuid().ToString("N");
        string folder = Path.Combine(Path.GetTempPath(), "toesig-hosts-" + Guid.NewGuid().ToString("N"));
        string bridge = Path.Combine(folder, "Toesig.Bridge.exe");
        using RegistryKey root = Registry.CurrentUser.CreateSubKey(subkey, writable: true);
        try
        {
            h.Expect(Throws<ArgumentException>(() => NativeMessagingRegistration.Register(root, folder, bridge)) && Throws<ArgumentException>(() => NativeMessagingRegistration.Register(root, folder, "Toesig.Bridge.exe")), "a bridge that does not exist, or is not named by its full path, is never registered");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(bridge, [0x4D, 0x5A]);
            string manifest = NativeMessagingRegistration.Register(root, folder, bridge);
            h.Expect(NativeMessagingRegistration.Browsers.All(b => root.OpenSubKey(b.Key)?.GetValue("") as string == manifest) && NativeMessagingRegistration.Browsers.Select(b => b.Browser).SequenceEqual(["Chrome", "Edge", "Brave"]), "each browser's own key names the manifest: Chrome's, Edge's and Brave's, in the user's own part of the registry");
            using JsonDocument written = JsonDocument.Parse(File.ReadAllText(manifest));
            JsonElement m = written.RootElement;
            h.Expect(m.GetProperty("name").GetString() == "com.toesig.bridge" && m.GetProperty("path").GetString() == bridge && m.GetProperty("type").GetString() == "stdio", "the manifest names the bridge and the host the extension asks for");
            h.Expect(m.GetProperty("allowed_origins").EnumerateArray().Select(o => o.GetString()).SequenceEqual(["chrome-extension" + "://" + NativeMessagingRegistration.ExtensionId + "/"]) && NativeMessagingRegistration.ExtensionId == "cpbcecjcfmhlofiehfcfdpjajkbjogkl", "and lets the extension's id alone start it");
            NativeMessagingRegistration.Unregister(root, folder);
            h.Expect(NativeMessagingRegistration.Browsers.All(b => root.OpenSubKey(b.Key) is null) && !File.Exists(manifest), "removed: every key and the manifest gone, as the uninstaller removes them");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subkey, throwOnMissingSubKey: false);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private static void Bridge(Harness h)
    {
        h.Section("the real bridge copies frames both ways without parsing them (W35-S14-AC5)");

        string built = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string bridge = Path.Combine(Repository.Root(), "src", "Toesig.Bridge", "bin", built, "net10.0-windows", "Toesig.Bridge.exe");
        h.Expect(File.Exists(bridge), "the bridge is built beside the tests");
        if (!File.Exists(bridge))
        {
            return;
        }

        var heard = new List<byte[]>();
        using var pipe = new ExtensionPipe(ExtensionPipe.NameFor(PeerIdentity.Self), _ => { });
        pipe.Received += (_, frame) =>
        {
            lock (heard)
            {
                heard.Add(frame);
            }
        };
        pipe.Start();
        using var process = Process.Start(new ProcessStartInfo(bridge) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            // Bytes that are not JSON at all: the bridge carries them as they are, so it parses nothing.
            byte[] odd = [.. Encoding.UTF8.GetBytes("not json \u00E9 "), 0x00, 0x01];
            Stream toBridge = process.StandardInput.BaseStream;
            toBridge.Write(LocalFraming.Encode(odd));
            toBridge.Flush();
            h.Expect(Eventually.Reaches(() => Count(heard), 1) && heard[0].SequenceEqual(odd), "the browser's frame reaches the agent byte for byte, though it is not even JSON");
            h.Expect(pipe.SendAsync(odd).GetAwaiter().GetResult(), "the agent sends one back");
            byte[]? back = LocalFraming.ReadAsync(process.StandardOutput.BaseStream, default).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            h.Expect(back is not null && back.SequenceEqual(odd), "and it reaches the browser byte for byte");
            byte[] whole = LocalFraming.Encode(Encoding.UTF8.GetBytes("in pieces"));
            foreach (byte piece in whole)
            {
                toBridge.WriteByte(piece);
                toBridge.Flush();
            }

            h.Expect(Eventually.Reaches(() => Count(heard), 2) && Encoding.UTF8.GetString(heard[1]) == "in pieces", "a frame the browser writes a byte at a time reaches the agent whole: the bridge copies a stream, it cuts nothing");
            pipe.Dispose();
            h.Expect(process.WaitForExit(5000), "and the bridge ends when the agent's side closes");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    private static NamedPipeClientStream? TryConnect(string name)
    {
        try
        {
            var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
            client.Connect(200);
            return client;
        }
        catch (Exception error) when (error is TimeoutException or IOException)
        {
            return null;
        }
    }

    private static bool Send(NamedPipeClientStream client, string text)
    {
        try
        {
            client.Write(LocalFraming.Encode(Encoding.UTF8.GetBytes(text)));
            client.Flush();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static NamedPipeClientStream Connect(string name)
    {
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        client.Connect(5000);
        return client;
    }

    // One frame from the client, or null when none comes within five seconds: a fault fails a check, never hangs the run.
    private static byte[]? Read(Stream client)
    {
        try
        {
            return LocalFraming.ReadAsync(client, default).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    // Whether the agent has closed the connection: a read that ends, or fails, within a second.
    private static bool Closed(NamedPipeClientStream client)
    {
        try
        {
            byte[] one = new byte[1];
            return client.ReadAsync(one).AsTask().WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult() == 0;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private static int Count<T>(List<T> list)
    {
        lock (list)
        {
            return list.Count;
        }
    }

    private static bool Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }
}
