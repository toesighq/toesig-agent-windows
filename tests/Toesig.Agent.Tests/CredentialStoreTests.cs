using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S3-AC1) The device credential kept with DPAPI for the current user (ADR-0078): no file in the agent's folder ever holds the
/// secret, plain, as hex, base64 or base64url, in ASCII or UTF-16; the blob is DPAPI's, made without the local-machine flag and under one
/// of this user's own master keys; and a rotation leaves no earlier secret that any file in the folder decrypts to. With it, the store's
/// half of W35-S3-AC5, which the connection completes by showing that nothing is sent: the credential opens only for the server and
/// relay it was saved for, however they are typed, so a configuration repointed after enrolment gets none. Reading never throws and
/// says why there is no credential; a save keeps the credential whole or throws, and no reader, missing folder or other save strands it.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class CredentialStoreTests
{
    // The tests' reserved host (the only made-up host the public scan allows); another origin is the same host on another port.
    private const string Destinations = "https://api.example.invalid wss://api.example.invalid";

    private static readonly string _tenant = Guid.NewGuid().ToString("D");

    // The device the tests' credentials are for, as the server would have named it at enrolment.
    private static readonly Guid _device = Guid.NewGuid();
    private static readonly LaunchConfiguration _school = Configure("https://api.example.invalid", "wss://api.example.invalid/ws");
    private static readonly LaunchConfiguration _schoolAsTyped = Configure("https://API.Example.invalid:443/", "wss://api.EXAMPLE.invalid:443/ws");
    private static readonly LaunchConfiguration _otherPin = Configure("https://api.example.invalid", "wss://api.example.invalid/ws", pin: 2);
    private static readonly LaunchConfiguration _otherServer = Configure("https://api.example.invalid:8443", "wss://api.example.invalid/ws");
    private static readonly LaunchConfiguration _otherRelay = Configure("https://api.example.invalid", "wss://api.example.invalid:8443/ws");

    // What reading threw, which it never should: each check that met a throw fails by its own name, and the last check names them.
    private static readonly List<string> _thrown = [];

    public static void Run(Harness h)
    {
        _thrown.Clear();
        string root = Path.Combine(Path.GetTempPath(), "toesig-credential-" + Guid.NewGuid().ToString("N"));
        try
        {
            string story = Path.Combine(root, "story");
            Directory.CreateDirectory(story);
            var said = new List<string>();
            var store = new CredentialStore(Path.Combine(story, "credential"), said.Add);
            byte[] first = RandomNumberGenerator.GetBytes(32);

            Kept(h, store, story, first);
            ProtectedForThisUser(h, store, first);
            Bound(h, store, said, first);
            byte[] second = Rotated(h, store, story, first);
            Durable(h, store, story, said, root, second);
            Refused(h, Path.Combine(root, "refused"));
            Forgotten(h, Path.Combine(root, "forgotten"));

            h.Expect(_thrown.Count == 0, $"and reading never threw{(_thrown.Count == 0 ? "" : $" (it threw {string.Join(", ", _thrown)})")}");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void Kept(Harness h, CredentialStore store, string folder, byte[] first)
    {
        h.Section("kept with DPAPI for this user, and in no file as itself (W35-S3-AC1)");

        h.Equal(CredentialStore.DestinationsOf(_school), Destinations, "the destinations are the server's origin and the relay's, in one spelling");
        h.Expect(Answer(store, _school, out _) == CredentialState.None, "before enrolment there is no credential");
        h.Expect(Saved(store, _school, first) is null && Answer(store, _school, out byte[]? loaded) == CredentialState.Kept && loaded.AsSpan().SequenceEqual(first), "the credential saved is the one read back");
        h.Expect(store.Load(_school, out Guid device, out _) == CredentialState.Kept && device == _device, "with the device it was issued for, which AgentHello names (ADR-0079 decision 7)");
        h.Expect(HeldNowhere(folder, first), "and no file in the agent's folder holds the secret, plain, as hex, base64 or base64url, in ASCII or UTF-16");
        h.Expect(Directory.GetFiles(folder).Length == 1, "one file, with nothing left beside it");
        h.Expect(Answer(store, _schoolAsTyped, out byte[]? typed) == CredentialState.Kept && typed.AsSpan().SequenceEqual(first), "the same server and relay typed in capitals, with the default port and a trailing slash, are the same destinations");
        h.Expect(Answer(store, _otherPin, out byte[]? pinned) == CredentialState.Kept && pinned.AsSpan().SequenceEqual(first), "and another pin is no other destination, so rotating a pin costs no computer its enrolment");
    }

    private static void ProtectedForThisUser(Harness h, CredentialStore store, byte[] first)
    {
        h.Section("the protection is DPAPI's, for this user");

        // Read with care, so a file that is missing or not in the store's format fails each check below by its own name.
        byte[] file = File.Exists(store.Path) ? File.ReadAllBytes(store.Path) : [];
        int start = file.Length < 5 ? file.Length : 5 + BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(1));
        byte[] blob = start >= 5 && start <= file.Length ? file[start..] : [];
        var header = IndependentDpapi.Header(blob);
        h.Expect(header is { Version: 1 } dpapi && dpapi.Provider == IndependentDpapi.Provider, "the file holds a DPAPI blob after the destinations it was saved for");
        h.Expect(header is { } made && (made.Flags & IndependentDpapi.LocalMachine) == 0, "made without the local-machine flag, as its header records");
        h.Expect(header is { } own && IndependentDpapi.IsThisUsersKey(own.MasterKey), "under one of this user's own master keys, kept in their profile, which is what DPAPI's current-user scope means");
        h.Expect(IndependentDpapi.Unprotect(blob, Encoding.UTF8.GetBytes(CredentialStore.DestinationsOf(_otherRelay))) is null, "it does not open with other destinations as its entropy");
        h.Expect(IndependentDpapi.Unprotect(blob, Encoding.UTF8.GetBytes(Destinations)) is { Length: 49 } record && record[0] == 1 && new Guid(record.AsSpan(1, 16), bigEndian: true) == _device && record.AsSpan(17).SequenceEqual(first), "and opens with its own, to the format byte, the device id and the secret");
    }

    private static void Bound(Harness h, CredentialStore store, List<string> said, byte[] first)
    {
        h.Section("bound to the server and relay it was saved for (the store's half of W35-S3-AC5)");

        h.Expect(Answer(store, _otherServer, out byte[]? toServer) == CredentialState.ForOtherDestinations && toServer is null, "asked for another server, the store gives nothing, and says it is for other destinations");
        h.Expect(Answer(store, _otherRelay, out byte[]? toRelay) == CredentialState.ForOtherDestinations && toRelay is null, "and the same for another relay, since the relay receives the credential too");
        h.Expect(said.Any(line => line.Contains("another server or relay", StringComparison.Ordinal)), "saying so in the log");
        h.Expect(!Mentions(said, first), "and never with the secret, in any of its forms");
    }

    private static byte[] Rotated(Harness h, CredentialStore store, string folder, byte[] first)
    {
        h.Section("a rotation leaves no earlier secret (W35-S3-AC1)");

        byte[] second = RandomNumberGenerator.GetBytes(32);
        h.Expect(Saved(store, _school, second) is null && Answer(store, _school, out byte[]? rotated) == CredentialState.Kept && rotated.AsSpan().SequenceEqual(second), "after a rotation the new credential is the one kept");
        h.Expect(HeldNowhere(folder, first) && HeldNowhere(folder, second), "neither secret is in any file as itself");
        h.Expect(!Directory.GetFiles(folder).Any(file => CredentialStore.Open(File.ReadAllBytes(file), _school, out _, out byte[]? opened) == CredentialState.Kept && opened.AsSpan().SequenceEqual(first)), "and no file in the folder decrypts to the earlier one");
        h.Expect(Directory.GetFiles(folder).Length == 1, "still one file, the earlier one replaced whole");
        return second;
    }

    private static void Durable(Harness h, CredentialStore store, string folder, List<string> said, string root, byte[] second)
    {
        h.Section("a save keeps the credential whole or throws, and nothing strands it");

        var firstRun = new CredentialStore(Path.Combine(root, "first-run", "Toesig", "credential"));
        byte[] fresh = RandomNumberGenerator.GetBytes(32);
        h.Expect(Saved(firstRun, _school, fresh) is null && Answer(firstRun, _school, out byte[]? there) == CredentialState.Kept && there.AsSpan().SequenceEqual(fresh), "on a first run the agent's folder is made, and the credential kept");

        // What saves that stopped half-way left: one ten minutes old, one that another save may still be writing and a stranger as
        // old as the first, so only its name keeps it.
        string stale = Path.Combine(folder, $"credential.{Guid.NewGuid():N}.new");
        string inFlight = Path.Combine(folder, $"credential.{Guid.NewGuid():N}.new");
        string stranger = Path.Combine(folder, "credential.not-ours.new");
        File.WriteAllBytes(stale, [9, 9, 9]);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddMinutes(-11));
        File.WriteAllBytes(inFlight, [8, 8, 8]);
        File.WriteAllBytes(stranger, [7, 7, 7]);
        File.SetLastWriteTimeUtc(stranger, DateTime.UtcNow.AddMinutes(-11));
        h.Expect(Saved(store, _school, second) is null && !File.Exists(stale), "what a save that stopped left behind is cleared by the next save once it is ten minutes old");
        h.Expect(File.Exists(inFlight), "but not sooner, since another save may still be writing it");
        h.Expect(File.Exists(stranger), "and a file named otherwise is left alone");
        File.Delete(inFlight);
        File.Delete(stranger);

        // A reader holds the file, as the agent's own read does for a moment, and lets go within the second the rename is retried for.
        byte[] third = RandomNumberGenerator.GetBytes(32);
        string? waited;
        using (var reader = new FileStream(store.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            Task release = Task.Run(() =>
            {
                Thread.Sleep(300);
                reader.Dispose();
            });
            waited = Saved(store, _school, third);
            release.Wait();
        }

        h.Expect(waited is null, $"a save waits for a reader to let go of the file, rather than failing{(waited is null ? "" : $" (it threw {waited})")}");
        h.Expect(Answer(store, _school, out byte[]? after) == CredentialState.Kept && after.AsSpan().SequenceEqual(third), "and keeps the new credential");

        string? refused;
        using (new FileStream(store.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            refused = Saved(store, _school, RandomNumberGenerator.GetBytes(32));
        }

        h.Expect(refused is not null, "a save while another program holds the file for longer than that throws");
        h.Expect(Answer(store, _school, out byte[]? kept) == CredentialState.Kept && kept.AsSpan().SequenceEqual(third), "leaving the earlier credential as it was");
        h.Expect(Directory.GetFiles(folder).Length == 1, "with nothing left beside it");

        using (new FileStream(store.Path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            h.Expect(Answer(store, _school, out byte[]? none) == CredentialState.Unreadable && none is null, "a credential held open by another program could not be read just now, which is not the same as none");
        }

        h.Expect(said.Any(line => line.Contains("could not be read just now", StringComparison.Ordinal)), "and the log says so, so the agent tries again rather than enrolling");

        // A folder where the file should be is refused by Windows on every try, as a refused permission would be.
        var blocked = new CredentialStore(Path.Combine(root, "blocked", "credential"));
        Directory.CreateDirectory(blocked.Path);
        h.Expect(Answer(blocked, _school, out _) == CredentialState.Unreadable, "a folder where the file should be could not be read either, which is still not none");

        // Held only for a moment, as another session's rename holds it, the file is read once it is let go. The read has started, and
        // met the held file, before the holder lets go, so passing shows that it tried again.
        CredentialState waitedFor;
        using (var holder = new FileStream(store.Path, FileMode.Open, FileAccess.Read, FileShare.None))
        using (var started = new ManualResetEventSlim())
        {
            Task<CredentialState> reading = Task.Run(() =>
            {
                started.Set();
                return store.Load(_school, out _, out _);
            });
            started.Wait();
            Thread.Sleep(100);
            holder.Dispose();
            waitedFor = reading.Result;
        }

        h.Expect(waitedFor == CredentialState.Kept, "a read that meets the file held open for a moment waits for it, rather than answering at once");
        h.Expect(Saved(store, _school, new byte[31]) == nameof(ArgumentException) && Saved(store, _school, new byte[33]) == nameof(ArgumentException), "a secret that is not 32 bytes is refused");
        h.Expect(Saved(store, _school, RandomNumberGenerator.GetBytes(32), Guid.Empty) == nameof(ArgumentException), "and so is a credential for the nil device, which names none");
        h.Expect(Answer(store, _school, out byte[]? untouched) == CredentialState.Kept && untouched.AsSpan().SequenceEqual(third), "and the kept credential is untouched");
    }

    private static void Refused(Harness h, string folder)
    {
        h.Section("what will not open is no credential: never a throw, and logged by its kind");

        Directory.CreateDirectory(folder);
        byte[] names = Encoding.UTF8.GetBytes(Destinations);
        byte[] secret = RandomNumberGenerator.GetBytes(32);

        // A record as the store writes one inside its blob (a format byte, the device id and the secret), here with the format, the
        // secret's length or the device chosen.
        byte[] Record(byte format, int length, Guid? device = null)
        {
            byte[] record = new byte[1 + 16 + length];
            record[0] = format;
            _ = (device ?? _device).TryWriteBytes(record.AsSpan(1, 16), bigEndian: true, out _);
            secret.AsSpan(0, Math.Min(32, length)).CopyTo(record.AsSpan(17));
            return record;
        }

        byte[] Blob(byte[] record) => IndependentDpapi.Protect(record, names);
        byte[] right = Blob(Record(1, 32));
        byte[] tooMany = Encoding.UTF8.GetBytes(new string('x', 1025));

        (string What, byte[] File)[] cases =
        [
            ("a file too short to say anything", [1, 2, 3]),
            ("a file whose format byte is another", Craft(2, names.Length, names, right)),
            ("destinations whose length is negative", Craft(1, -1, names, right)),
            ("destinations whose length is nought", Craft(1, 0, names, right)),
            ("destinations longer than any server and relay", Craft(1, tooMany.Length, tooMany, right)),
            ("destinations that run past the end of the file", Craft(1, names.Length + 100, names, [])),
            ("nothing after the destinations", Craft(1, names.Length, names, [])),
            ("something after them that is not a DPAPI blob", Craft(1, names.Length, names, RandomNumberGenerator.GetBytes(200))),
            ("a blob made for other destinations, under these ones' names", Craft(1, names.Length, names, IndependentDpapi.Protect(Record(1, 32), Encoding.UTF8.GetBytes(CredentialStore.DestinationsOf(_otherServer))))),
            ("a record whose format byte is another", Craft(1, names.Length, names, Blob(Record(2, 32)))),
            ("a record a byte short", Craft(1, names.Length, names, Blob(Record(1, 31)))),
            ("a record a byte long", Craft(1, names.Length, names, Blob(Record(1, 33)))),
            ("a record for the nil device", Craft(1, names.Length, names, Blob(Record(1, 32, Guid.Empty)))),
        ];

        foreach ((string what, byte[] file) in cases)
        {
            string path = Path.Combine(folder, "credential");
            File.WriteAllBytes(path, file);
            var said = new List<string>();
            h.Expect(Answer(new CredentialStore(path, said.Add), _school, out byte[]? none) == CredentialState.WillNotOpen && none is null && said.Any(line => line.Contains("will not open", StringComparison.Ordinal)), $"{what} will not open, and is logged so");
        }

        h.Expect(CredentialStore.Open(Craft(1, names.Length, names, right), _school, out Guid controlDevice, out byte[]? control) == CredentialState.Kept && controlDevice == _device && control.AsSpan().SequenceEqual(secret), "while the same file made rightly opens, so each refusal above is for its own fault");

        string large = Path.Combine(folder, "large");
        File.WriteAllBytes(large, new byte[(16 * 1024) + 1]);
        var told = new List<string>();
        h.Expect(Answer(new CredentialStore(large, told.Add), _school, out _) == CredentialState.WillNotOpen && told.Any(line => line.Contains("larger than any credential", StringComparison.Ordinal)), "a file larger than 16 KiB is not read at all");
        h.Expect(Answer(new CredentialStore(Path.Combine(folder, "missing")), _school, out _) == CredentialState.None, "a missing file is none");
        h.Expect(Answer(new CredentialStore(Path.Combine(folder, "never-made", "credential")), _school, out _) == CredentialState.None, "and so is a folder never made");
    }

    private static void Forgotten(Harness h, string folder)
    {
        h.Section("deleting forgets the credential, for unenrolment and revocation");

        var store = new CredentialStore(Path.Combine(folder, "credential"));
        h.Expect(Saved(store, _school, RandomNumberGenerator.GetBytes(32)) is null, "a credential is kept");
        File.WriteAllBytes(Path.Combine(folder, $"credential.{Guid.NewGuid():N}.new"), [1, 2, 3]);

        // Another program holds the file for longer than deleting tries: deleting throws, and still clears what saves left.
        string? refused;
        using (new FileStream(store.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            refused = Deleted(store);
        }

        h.Expect(refused is not null && File.Exists(store.Path), "deleting a file another program holds for longer than a second throws, and the file stays for a later try");
        h.Expect(Directory.GetFiles(folder).Length == 1, "while what a save left beside it is cleared all the same, however new");

        // Held only for a moment, the file is deleted once it is let go.
        string? waited;
        using (var reader = new FileStream(store.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Task release = Task.Run(() =>
            {
                Thread.Sleep(300);
                reader.Dispose();
            });
            waited = Deleted(store);
            release.Wait();
        }

        h.Expect(waited is null && Answer(store, _school, out _) == CredentialState.None, "deleting waits for a reader to let go, and then there is none");
        h.Expect(Directory.GetFiles(folder).Length == 0, "and nothing is left in the folder");
        h.Expect(Deleted(store) is null, "deleting again is no error");
        h.Expect(Deleted(new CredentialStore(Path.Combine(folder, "never-made", "credential"))) is null, "nor is deleting where the folder was never made");
    }

    private static LaunchConfiguration Configure(string server, string relay, byte pin = 1) =>
        LaunchConfiguration.Create(server, relay, _tenant, [Convert.ToBase64String(Enumerable.Repeat(pin, 32).ToArray())], null).Configuration
        ?? throw new InvalidOperationException($"the test's configuration for {server} is refused");

    // A file in the store's format, with each part chosen: format byte, declared destinations length, destinations, blob.
    private static byte[] Craft(byte format, int declared, byte[] names, byte[] blob)
    {
        byte[] file = new byte[5 + names.Length + blob.Length];
        file[0] = format;
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(1), declared);
        names.CopyTo(file, 5);
        blob.CopyTo(file, 5 + names.Length);
        return file;
    }

    private static CredentialState Answer(CredentialStore store, LaunchConfiguration where, out byte[]? secret)
    {
        try
        {
            CredentialState state = store.Load(where, out Guid device, out secret);
            return state == CredentialState.Kept && device != _device ? (CredentialState)(-2) : state;
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            _thrown.Add(error.GetType().Name);
            secret = null;
            return (CredentialState)(-1);
        }
    }

    // Null when the save kept the credential, else the name of what it threw.
    private static string? Saved(CredentialStore store, LaunchConfiguration where, byte[] secret, Guid? device = null)
    {
        try
        {
            store.Save(where, device ?? _device, secret);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            return error.GetType().Name;
        }
    }

    private static string? Deleted(CredentialStore store)
    {
        try
        {
            store.Delete();
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return error.GetType().Name;
        }
    }

    // The secret written as text: hex in either case, base64 and base64url, the form the credential travels in (ADR-0032).
    private static string[] TextForms(byte[] secret)
    {
        string hex = Convert.ToHexString(secret);
        string base64 = Convert.ToBase64String(secret);
        return [hex, hex.ToLowerInvariant(), base64, base64.TrimEnd('=').Replace('+', '-').Replace('/', '_')];
    }

    // Whether no file under the folder holds the secret as raw bytes, or as any of its text forms in ASCII or UTF-16.
    private static bool HeldNowhere(string folder, byte[] secret)
    {
        var forms = new List<byte[]> { secret };
        foreach (string text in TextForms(secret))
        {
            forms.Add(Encoding.ASCII.GetBytes(text));
            forms.Add(Encoding.Unicode.GetBytes(text));
        }

        return Directory.GetFiles(folder, "*", SearchOption.AllDirectories).All(file =>
        {
            byte[] bytes = File.ReadAllBytes(file);
            return forms.All(form => bytes.AsSpan().IndexOf(form) < 0);
        });
    }

    private static bool Mentions(List<string> lines, byte[] secret) =>
        lines.Any(line => TextForms(secret).Any(form => line.Contains(form, StringComparison.Ordinal)));
}
