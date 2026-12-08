using System.Buffers.Text;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Core.Install;

/// <summary>
/// The school told that a computer is being uninstalled (W12-S3-AC6, W11-S6-AC1, W35-S22-AC8): <c>POST /api/device/uninstall</c> with the
/// device credential over the pinned connection, before the credential is removed, so the server revokes it and, during a membership,
/// writes the audit row that says the computer left supervision without a release. Best effort and bounded: an uninstall never waits long
/// on a school it cannot reach, and what the parent is told says which it was (UninstallCopy).
/// </summary>
[SupportedOSPlatform("windows")]
public static class SchoolNotice
{
    /// <summary>The server's route, relative to its address.</summary>
    public const string Path = "api/device/uninstall";

    /// <summary>How long the uninstall waits for the school before going on without it.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Tells the school, and says what became of it: told only when the server answered with success; no school to tell when this computer
    /// keeps no credential, having never been set up with one; and not told for a refusal, a school out of reach or out of time. Each is said
    /// in the log, never thrown.
    /// </summary>
    public static async Task<UninstallNotice> TellAsync(LaunchConfiguration where, CredentialStore store, HttpMessageInvoker pinned, Action<string> log, TimeSpan? patience = null)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(pinned);
        ArgumentNullException.ThrowIfNull(log);
        if (store.Load(where, out _, out byte[]? secret) != CredentialState.Kept || secret is null)
        {
            if (secret is not null)
            {
                CryptographicOperations.ZeroMemory(secret);
            }

            log("the school was not told of the uninstall: this computer keeps no credential for it");
            return UninstallNotice.NoSchool;
        }

        try
        {
            using var within = new CancellationTokenSource(patience ?? Patience);
            // No body and no content type: the route takes none, and a JSON content type with an empty body is refused (W22-S10).
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(where.Server, Path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Base64Url.EncodeToString(secret));
            using HttpResponseMessage response = await pinned.SendAsync(request, within.Token).ConfigureAwait(false);
            bool told = response.IsSuccessStatusCode;
            log(told ? "the school was told this computer is being uninstalled" : $"the school did not take the uninstall's notice ({(int)response.StatusCode})");
            return told ? UninstallNotice.Told : UninstallNotice.NotTold;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException)
        {
            log($"the school could not be told this computer is being uninstalled ({error.GetType().Name})");
            return UninstallNotice.NotTold;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }
}

/// <summary>What the uninstall's dialogs say, held here so the checks on what a family reads can walk it (W35-S22-AC8).</summary>
public static class UninstallCopy
{
    /// <summary>The question before anything is removed.</summary>
    public const string Ask = "Remove Toesig from this computer? If this computer can reach your child's school, Toesig tells the school it has been removed.";

    /// <summary>The school told.</summary>
    public const string SchoolTold = "Your child's school has been told.";

    /// <summary>The school not told, and what it will see instead.</summary>
    public const string SchoolNotTold = "Your child's school could not be told, so it will see that this computer has stopped connecting.";

    /// <summary>No school to tell: this computer was never set up with one (the senior review of W35's fifty-first milestone, L5).</summary>
    public const string NoSchoolToTell = "Toesig was not set up with a school on this computer, so there was no school to tell.";

    /// <summary>What the parent is told once the removal is done: what was removed, then what became of telling the school.</summary>
    public static string Done(IReadOnlyList<string> left, UninstallNotice told)
    {
        ArgumentNullException.ThrowIfNull(left);
        string removed = left.Count == 0
            ? "Toesig has been removed from this computer."
            : $"Toesig has been removed, except {string.Join(" and ", left)}. Restart the computer, then remove Toesig again from Settings.";
        string school = told switch
        {
            UninstallNotice.Told => SchoolTold,
            UninstallNotice.NoSchool => NoSchoolToTell,
            _ => SchoolNotTold,
        };
        return $"{removed} {school}";
    }

    /// <summary>Every sentence of the agent's own the uninstall says, for the honesty checks.</summary>
    public static IReadOnlyList<string> All { get; } = [Ask, SchoolTold, SchoolNotTold, NoSchoolToTell, Done([], UninstallNotice.Told), Done([], UninstallNotice.NotTold), Done([], UninstallNotice.NoSchool)];
}

/// <summary>What became of telling the school about an uninstall.</summary>
public enum UninstallNotice
{
    /// <summary>The server took the notice.</summary>
    Told,

    /// <summary>The school was there to tell and was not told: refused, out of reach or out of time.</summary>
    NotTold,

    /// <summary>This computer keeps no credential, having never been set up with a school, so there was no school to tell.</summary>
    NoSchool,
}
