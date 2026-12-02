using System.Security.Cryptography;
using System.Text;
using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S3-AC1) @ac(W35-S3-AC5) The device credential kept with DPAPI for the current user (ADR-0078): no file in the agent's
/// folder ever holds the secret, plain, as hex or as base64; it opens only for the server it was saved for, so a configuration
/// repointed after enrolment gets nothing; a rotation leaves no earlier secret that any file in the folder decrypts to; and a blob that
/// will not open is no credential at all, never a throw.
/// </summary>
internal static class CredentialStoreTests
{
    // The tests' reserved server (the only made-up host the public scan allows), and the same host on another port: another origin.
    private const string School = "https://api.example.invalid";
    private const string Elsewhere = "https://api.example.invalid:8443";

    public static void Run(Harness h)
    {
        string folder = Path.Combine(Path.GetTempPath(), "toesig-credential-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            h.Section("kept with DPAPI for this user, and in no file as itself");

            var said = new List<string>();
            var thrown = new List<string>();
            var store = new CredentialStore(Path.Combine(folder, "credential"), said.Add);

            // The store's answer, with anything it threw noted, so a store that should never throw fails each check by its own name.
            byte[]? Answer(CredentialStore from, string origin)
            {
                try
                {
                    return from.Load(origin);
                }
                catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException)
                {
                    thrown.Add(error.GetType().Name);
                    return null;
                }
            }

            byte[] first = RandomNumberGenerator.GetBytes(32);
            h.Expect(Answer(store, School) is null && thrown.Count == 0, "before enrolment there is no credential");
            store.Save(School, first);
            h.Expect(Answer(store, School) is { } loaded && loaded.AsSpan().SequenceEqual(first), "the credential saved for a server is the one it gets back");
            h.Expect(HeldNowhere(folder, first), "and no file in the agent's folder holds the secret, plain, as hex or as base64");
            h.Expect(Directory.GetFiles(folder).Length == 1, "one file, the protected blob, with nothing left beside it");

            h.Section("bound to the server it was enrolled with (W35-S3-AC5)");

            h.Expect(Answer(store, Elsewhere) is null && thrown.Count == 0, "asked for any other server, the store gives nothing, so a repointed configuration gets no credential");
            h.Expect(Answer(store, School + "/") is null && Answer(store, "https://API.example.invalid") is null && thrown.Count == 0, "and an origin written differently is another origin: nothing is guessed");
            h.Expect(said.Any(line => line.Contains("not for this server", StringComparison.Ordinal)) && !said.Any(line => line.Contains(Convert.ToHexString(first), StringComparison.OrdinalIgnoreCase)), "saying so in the log, never with the secret");

            h.Section("a rotation leaves no earlier secret, and a blob that will not open is no credential");

            byte[] second = RandomNumberGenerator.GetBytes(32);
            store.Save(School, second);
            h.Expect(Answer(store, School) is { } rotated && rotated.AsSpan().SequenceEqual(second), "after a rotation the new credential is the one kept");
            h.Expect(HeldNowhere(folder, first) && HeldNowhere(folder, second), "neither secret is in any file as itself");
            h.Expect(!Directory.GetFiles(folder).Any(file => CredentialStore.Opens(File.ReadAllBytes(file), School) is { } opened && opened.AsSpan().SequenceEqual(first)), "and no file in the folder decrypts to the earlier one");
            h.Expect(Directory.GetFiles(folder).Length == 1, "still one file, the earlier blob replaced whole");

            string damaged = Path.Combine(folder, "damaged");
            File.WriteAllBytes(damaged, [1, 2, 3, 4, 5]);
            thrown.Clear();
            h.Expect(Answer(new CredentialStore(damaged, said.Add), School) is null && thrown.Count == 0, $"a damaged blob is no credential, never a throw{(thrown.Count == 0 ? "" : $" (it threw {thrown[0]})")}");
            File.Delete(damaged);
            h.Expect(Answer(new CredentialStore(Path.Combine(folder, "missing"), said.Add), School) is null && thrown.Count == 0, "nor is a missing one");

            // A save that stopped before its rename leaves a protected blob beside the credential; the next save clears it, and only it.
            string leftover = Path.Combine(folder, $"credential.{Guid.NewGuid():N}.new");
            string stranger = Path.Combine(folder, "credential.not-ours.new");
            File.WriteAllBytes(leftover, [9, 9, 9]);
            File.WriteAllBytes(stranger, [8, 8, 8]);
            store.Save(School, second);
            h.Expect(!File.Exists(leftover) && File.Exists(stranger), "what a save that stopped half-way left is cleared by the next, and a file named otherwise is left alone");
            File.Delete(stranger);

            h.Section("the protection is DPAPI's, for this user");

            byte[] blob = File.ReadAllBytes(Path.Combine(folder, "credential"));
            h.Expect(Unprotects(blob, entropy: Encoding.UTF8.GetBytes(Elsewhere)) is null, "the blob does not open with another server's origin as its entropy");
            h.Expect(Unprotects(blob, entropy: Encoding.UTF8.GetBytes(School)) is not null, "and opens with its own, for this user, which is what DPAPI's current-user scope means");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // Whether no file under the folder holds the secret, as raw bytes, as hex (either case) or as base64.
    private static bool HeldNowhere(string folder, byte[] secret)
    {
        byte[][] forms =
        [
            secret,
            Encoding.ASCII.GetBytes(Convert.ToHexString(secret)),
            Encoding.ASCII.GetBytes(Convert.ToHexString(secret).ToLowerInvariant()),
            Encoding.ASCII.GetBytes(Convert.ToBase64String(secret)),
        ];
        return Directory.GetFiles(folder, "*", SearchOption.AllDirectories).All(file =>
        {
            byte[] bytes = File.ReadAllBytes(file);
            return forms.All(form => bytes.AsSpan().IndexOf(form) < 0);
        });
    }

    // DPAPI's own unprotect, called here independently of the store, so the store's protection is seen from outside it.
    private static byte[]? Unprotects(byte[] blob, byte[] entropy) => IndependentDpapi.Unprotect(blob, entropy);
}
