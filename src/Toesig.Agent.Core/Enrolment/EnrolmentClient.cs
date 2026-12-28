using System.Buffers.Text;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Core.Enrolment;

/// <summary>What became of an enrolment (ADR-0079 decision 6), for setup to word for the parent.</summary>
public enum EnrolmentOutcome
{
    /// <summary>The school's server enrolled the computer, and its credential and device id are kept.</summary>
    Enrolled,

    /// <summary>What was typed is not eight characters of the code's alphabet, so nothing was sent.</summary>
    CodeNotValid,

    /// <summary>The computer's serial could not be read, so nothing was sent.</summary>
    NoIdentity,

    /// <summary>A refusal the server tells apart, named by <see cref="EnrolmentResult.Reason"/>.</summary>
    Refused,

    /// <summary>The code was not accepted: unknown, spent, expired or withdrawn, which the server does not tell apart.</summary>
    NotAccepted,

    /// <summary>Too many tries: the server asks the parent to wait.</summary>
    TooManyTries,

    /// <summary>The server answered with a redirect, which is never followed.</summary>
    Redirected,

    /// <summary>The server's certificate did not validate, or an authority's key matched and it could not be shown not revoked.</summary>
    CertificateRefused,

    /// <summary>The server could not be reached.</summary>
    Unreachable,

    /// <summary>The server answered with a failure of its own.</summary>
    ServerError,

    /// <summary>An answer the server never gives a well-formed enrolment: the agent's own mistake, or something between it and the server, logged by its status.</summary>
    ProtocolError,

    /// <summary>The server's answer to an enrolment was not as the protocol says, so nothing was kept.</summary>
    Malformed,

    /// <summary>The server enrolled the computer, but its credential could not be kept: the school must enrol it again.</summary>
    NotKept,

    /// <summary>The server's certificate validated and was not the school's server this copy was set up for (W35-S22-AC11).</summary>
    ServerNotRecognised,

    /// <summary>The connection could not be made secure for a reason below the agent's own check, which refused nothing (W35-S22-AC11).</summary>
    ConnectionNotSetUp,

    /// <summary>No answer within the enrolment's wait, whether or not the server was reached, which is not known (W35-S22-AC10, W55-S2-AC1).</summary>
    TimedOut,

    /// <summary>
    /// The server enrolled the computer and named no school it belongs to that the agent takes, and setup was given none (W50-S8, D149):
    /// nothing was kept, since the agent would have no school to run for. The code is used.
    /// </summary>
    NoSchool,

    /// <summary>No server answers to the school's name in front of the code, or there is no name (W61-S10).</summary>
    SchoolNotFound,

    /// <summary>A server answered to that name and could not show a card that Toesig signed for it (W61-S10). It was sent nothing.</summary>
    ServerNotProven,

    /// <summary>The school's server did not give its card in time (W61-S10), so the code was not sent.</summary>
    CardNotInTime,
}

/// <summary>
/// An enrolment's outcome, the reason when the server told it apart, whether the server enrolled the computer again, and the school this
/// computer joined, once enrolled (W50-S8).
/// </summary>
public sealed record EnrolmentResult(EnrolmentOutcome Outcome, string? Reason = null, bool ReEnrolled = false, Guid? School = null);

/// <summary>
/// Redeems an enrolment code with the school's server (W35-S3-AC2, ADR-0079 decision 6). The code comes from setup's window, never a
/// command line or a file; it is held only for the request and never logged. It is normalised as the server does and refused before
/// anything is sent unless it is eight characters of the server's alphabet, with or without its school's short name in front. The request carries the serial (ADR-0078 decision 6),
/// the platform, the computer's name and the agent's version, and never a credential. A 201 must carry a UUID and the canonical
/// base64url of 32 bytes, which are kept together before anything relies on them; a redirect is never followed. The code decides the
/// school (W50-S8, D149): the one the 201 names wins over any setup was given, and the agent's configuration naming it is kept
/// (<see cref="KeepJoined"/>) before the credential is; with no school from either, nothing is kept.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class EnrolmentClient(LaunchConfiguration where, CredentialStore store, HttpMessageInvoker http, string agentVersion, Action<string>? log = null, HandshakeVerdicts? verdicts = null)
{
    /// <summary>The server's code alphabet: no O or 0, no I, L or 1. Keeping it, and <see cref="ToldApart"/>, the same as the server's is W35-S1-AC8's, still open.</summary>
    public const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    /// <summary>The refusals the server tells apart, each reaching the parent as a sentence of its own (W35-S3-AC4).</summary>
    public static readonly IReadOnlySet<string> ToldApart = new HashSet<string>(StringComparer.Ordinal)
    {
        "machine_already_enrolled",
        "student_has_computer",
        "code_predates_withdrawal",
        "computer_still_supervised",
        "code_for_another_school",
    };

    // The most of an answer that is read.
    private const int LargestAnswer = 64 * 1024;

    /// <summary>
    /// Keeps the agent's configuration, naming the school this computer joins, before the credential is kept (W50-S8): setup's writes the
    /// agent's launch configuration with it, so the agent never has a credential without its school. One that throws keeps nothing. What
    /// it returns undoes it, and is run when the credential then cannot be kept (the security review of W50, S3).
    /// </summary>
    public Func<LaunchConfiguration, Action?>? KeepJoined { get; init; }

    /// <summary>How long an enrolment may take in all: thirty seconds, shorter in the tests.</summary>
    public TimeSpan Wait { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The code as the server reads it (trimmed, upper case, letters and digits only), or null when it cannot be a code.</summary>
    public static string? NormalisedCode(string? typed)
    {
        if (typed is null)
        {
            return null;
        }

        string code = string.Concat(typed.Trim().ToUpperInvariant().Where(char.IsAsciiLetterOrDigit));
        return code.Length == Setup.EnrolmentCodeEntry.Length && code.All(Alphabet.Contains) ? code : null;
    }

    /// <summary>
    /// What is sent for a code: with its school's short name in front when it was given with one (W61-S10), which the server reads to refuse
    /// a code from another school in words of its own, and otherwise the eight alone; null when it cannot be a code.
    /// </summary>
    public static string? Sent(string? typed) =>
        Setup.NamedCode.TryRead(typed, out Setup.NamedCode? named) ? (named.Code.All(Alphabet.Contains) ? named.Text : null) : NormalisedCode(typed);

    /// <summary>The credential as the server sends it: the one canonical base64url spelling of 32 bytes, with no padding.</summary>
    public static bool TryReadCredential(string? text, out byte[]? secret)
    {
        secret = null;
        if (text is not { Length: 43 } || !Base64Url.IsValid(text))
        {
            return false;
        }

        // .NET's check already refuses stray bits and whitespace; the spelling is compared all the same, so the one-spelling rule (which
        // also makes the 43 characters exactly 32 bytes) holds whatever a later .NET's check lets through.
        byte[] bytes = Base64Url.DecodeFromChars(text);
        if (!string.Equals(Base64Url.EncodeToString(bytes), text, StringComparison.Ordinal))
        {
            CryptographicOperations.ZeroMemory(bytes);
            return false;
        }

        secret = bytes;
        return true;
    }

    /// <summary>A 201's answer: the device id, the credential and whether the computer was enrolled again; false when malformed.</summary>
    public static bool TryReadAnswer(ReadOnlyMemory<byte> json, out Guid deviceId, out byte[]? secret, out bool reEnrolled) =>
        TryReadAnswer(json, out deviceId, out secret, out reEnrolled, out _, out _);

    /// <summary>
    /// As the answer above, with the school it names (W50-S8, D149): a UUID written with hyphens, or null when it names none (a server before
    /// W43, or null) or one the agent does not take (another form, the nil UUID, not a string), which <paramref name="schoolUnread"/> tells
    /// apart for the log. A school that cannot be read never refuses the answer: setup decides what having none means.
    /// </summary>
    public static bool TryReadAnswer(ReadOnlyMemory<byte> json, out Guid deviceId, out byte[]? secret, out bool reEnrolled, out Guid? school, out bool schoolUnread)
    {
        deviceId = Guid.Empty;
        secret = null;
        reEnrolled = false;
        school = null;
        schoolUnread = false;
        try
        {
            // Parse, not ParseValue: anything after the one object refuses the answer.
            using JsonDocument answer = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            JsonElement root = answer.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("deviceId", out JsonElement device) || device.ValueKind != JsonValueKind.String
                || !Guid.TryParseExact(device.GetString(), "D", out Guid id) || id == Guid.Empty
                || !root.TryGetProperty("credential", out JsonElement credential) || credential.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("reEnrolled", out JsonElement again) || again.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || !TryReadCredential(credential.GetString(), out secret))
            {
                return false;
            }

            deviceId = id;
            reEnrolled = again.ValueKind == JsonValueKind.True;
            if (root.TryGetProperty("tenantId", out JsonElement tenant) && tenant.ValueKind != JsonValueKind.Null)
            {
                bool taken = tenant.ValueKind == JsonValueKind.String && Guid.TryParseExact(tenant.GetString(), "D", out Guid named) && named != Guid.Empty;
                school = taken ? Guid.ParseExact(tenant.GetString()!, "D") : null;
                schoolUnread = !taken;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The school this computer joins (W50-S8, D149, as the Mac's SetupAssembly.school): the code's, as the server named it, whatever setup
    /// was given, a difference said in the log and never resolved in silence; the one setup was given only when the server named none it
    /// takes (a server before W43), which the log says too; and none with neither.
    /// </summary>
    public static Guid? School(Guid? answered, Guid? given, Action<string>? log)
    {
        if (answered is { } code)
        {
            if (given is { } named && named != code)
            {
                log?.Invoke($"setup: this setup named school {named:D} and the code belongs to school {code:D}: it joins the code's school");
            }

            return code;
        }

        if (given is { } installer)
        {
            log?.Invoke($"the school's server did not say which school the code is for, so this computer joins the school setup was given ({installer:D})");
            return installer;
        }

        return null;
    }

    /// <summary>Redeems the code the parent typed. Never throws for anything the network or the server does; the caller's own cancellation ends it as cancellation does.</summary>
    public async Task<EnrolmentResult> RedeemAsync(string typedCode, CancellationToken cancel = default)
    {
        if (Sent(typedCode) is not { } code)
        {
            return new EnrolmentResult(EnrolmentOutcome.CodeNotValid);
        }

        if (DeviceIdentity.Serial(where) is not { } serial)
        {
            log?.Invoke("the computer's serial could not be read, so the code was not sent");
            return new EnrolmentResult(EnrolmentOutcome.NoIdentity);
        }

        byte[] body = Body(code, serial);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(where.Server, "api/enrol/redeem"))
        {
            Content = new ByteArrayContent(body),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(Wait);
        try
        {
            verdicts?.Forget();
            using HttpResponseMessage response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            return await Answered(response, timeout.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.SecureConnectionError && (verdicts is not null || error.InnerException is AuthenticationException))
        {
            // Which of three it was decides where the parent is sent (W35-S22-AC11, as the Mac's W18-S7-AC2).
            HandshakeFailure failure = HandshakeVerdicts.Of(error, verdicts);
            log?.Invoke($"enrolment was refused because the connection to the school's server could not be made secure ({failure})");
            return new EnrolmentResult(failure switch
            {
                HandshakeFailure.ServerNotRecognised => EnrolmentOutcome.ServerNotRecognised,
                HandshakeFailure.ConnectionNotSetUp => EnrolmentOutcome.ConnectionNotSetUp,
                _ => EnrolmentOutcome.CertificateRefused,
            });
        }
        catch (HttpRequestException error)
        {
            log?.Invoke($"the school's server could not be reached for enrolment ({error.HttpRequestError})");
            return new EnrolmentResult(EnrolmentOutcome.Unreachable);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            // Only the enrolment's own wait running out is no answer in time (W55-S2-AC1); anything else given up, a connection
            // that never opened, is one that could not be reached (W35-S22-AC10, told apart as the Mac tells them, W15-S1-AC1).
            bool waited = timeout.IsCancellationRequested;
            log?.Invoke(waited ? "the school's server did not answer the enrolment in time" : "the connection to the school's server was given up before it was made");
            return new EnrolmentResult(waited ? EnrolmentOutcome.TimedOut : EnrolmentOutcome.Unreachable);
        }
        finally
        {
            // The code, as sent, is wiped; the string it came from cannot be.
            CryptographicOperations.ZeroMemory(body);
        }
    }

    private async Task<EnrolmentResult> Answered(HttpResponseMessage response, CancellationToken cancel)
    {
        int status = (int)response.StatusCode;
        if (status is >= 300 and < 400)
        {
            log?.Invoke($"the school's server answered the enrolment with a redirect ({status}), which is never followed");
            return new EnrolmentResult(EnrolmentOutcome.Redirected);
        }

        // Only a 201 or a 400 is read: any other answer is judged by its status, and a body that stalls cannot hold it.
        byte[]? answer = status is 201 or 400 ? await Read(response.Content, cancel).ConfigureAwait(false) : null;
        try
        {
            return Judged(status, answer);
        }
        finally
        {
            // The answer held the credential as text; it is wiped once read.
            CryptographicOperations.ZeroMemory(answer);
        }
    }

    private EnrolmentResult Judged(int status, byte[]? answer)
    {
        if (status == 201)
        {
            if (answer is null || !TryReadAnswer(answer, out Guid deviceId, out byte[]? secret, out bool reEnrolled, out Guid? answered, out bool unread))
            {
                log?.Invoke("the school's server answered the enrolment in a form the agent does not take, so nothing was kept");
                return new EnrolmentResult(EnrolmentOutcome.Malformed);
            }

            try
            {
                return Joined(deviceId, secret, reEnrolled, answered, unread);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }
        }

        if (status == 400 && answer is not null && IsRefusal(answer, out string? reason))
        {
            return reason is not null ? new EnrolmentResult(EnrolmentOutcome.Refused, reason) : new EnrolmentResult(EnrolmentOutcome.NotAccepted);
        }

        if (status == 429)
        {
            return new EnrolmentResult(EnrolmentOutcome.TooManyTries);
        }

        if (status >= 500)
        {
            log?.Invoke($"the school's server failed the enrolment ({status})");
            return new EnrolmentResult(EnrolmentOutcome.ServerError);
        }

        log?.Invoke($"the school's server gave the enrolment an unexpected answer ({status}): the agent's own mistake, or something between it and the server");
        return new EnrolmentResult(EnrolmentOutcome.ProtocolError);
    }

    // The school decided before anything is kept (W50-S8): none, and nothing is; otherwise the agent's configuration naming it, then the
    // credential, so the agent never has a credential without its school, and a configuration that cannot be written keeps no credential.
    private EnrolmentResult Joined(Guid deviceId, byte[]? secret, bool reEnrolled, Guid? answered, bool unread)
    {
        if (unread)
        {
            log?.Invoke("the school's server named the code's school in a form the agent does not take");
        }

        if (School(answered, where.NamedTenant, log) is not { } school)
        {
            log?.Invoke("the school's server did not say which school this computer belongs to, and setup was given none, so nothing was kept: the code is used, and the school must give a new one");
            return new EnrolmentResult(EnrolmentOutcome.NoSchool);
        }

        LaunchConfiguration joined = where.WithTenant(school);
        Action? undo;
        try
        {
            undo = KeepJoined?.Invoke(joined);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"the school's server enrolled this computer, but the agent's configuration could not be written ({error.GetType().Name}), so nothing was kept and the school must enrol it again");
            return new EnrolmentResult(EnrolmentOutcome.NotKept);
        }

        try
        {
            store.Save(joined, deviceId, secret);
            return new EnrolmentResult(EnrolmentOutcome.Enrolled, ReEnrolled: reEnrolled, School: school);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            log?.Invoke($"the school's server enrolled this computer, but its credential could not be kept ({error.GetType().Name}), so the school must enrol it again");
            PutBack(undo);
            return new EnrolmentResult(EnrolmentOutcome.NotKept);
        }
        catch
        {
            // Whatever else the store throws, the configuration is taken back before it goes on (the senior review of W50's second round, Q4).
            PutBack(undo);
            throw;
        }
    }

    // The configuration written for this enrolment taken back, so the agent never starts with a credential from before and the school just
    // named (the security review of W50, S3). Where it cannot be put back, the credential from before is taken away instead, so the agent
    // reads as not enrolled until the school enrols it again rather than starting with the one and the other (the second round's T1).
    private void PutBack(Action? undo)
    {
        try
        {
            undo?.Invoke();
        }
        catch (Exception undoing) when (undoing is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"the agent's configuration from before this enrolment could not be put back ({undoing.GetType().Name}), so the credential from before is taken away");
            try
            {
                store.Delete();
            }
            catch (Exception deleting) when (deleting is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"and the credential from before could not be taken away ({deleting.GetType().Name})");
            }
        }
    }

    private byte[] Body(string code, string serial)
    {
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("code", code);
            writer.WriteString("serial", serial);
            writer.WriteString("platform", "WINDOWS");
            writer.WriteString("hostname", DeviceIdentity.Hostname);
            writer.WriteString("agentVersion", agentVersion);
            writer.WriteEndObject();
        }

        return body.ToArray();
    }

    // Whether a 400 is the server's refusal of a code (its error enrolment_failed), with the reason when it is one the server tells
    // apart; any other 400 means the agent's request was not as the server takes it.
    private static bool IsRefusal(byte[] answer, out string? toldApart)
    {
        toldApart = null;
        try
        {
            using JsonDocument refusal = JsonDocument.Parse(answer, new JsonDocumentOptions { MaxDepth = 4 });
            JsonElement root = refusal.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("error", out JsonElement error) || !error.ValueEquals("enrolment_failed"))
            {
                return false;
            }

            string? named = root.TryGetProperty("reason", out JsonElement reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null;
            toldApart = named is not null && ToldApart.Contains(named) ? named : null;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // At most the largest answer the agent takes; null for a longer one, read no further. The buffers it was read through are wiped,
    // as far as the agent holds them: a copy the network stack or the collector made is beyond it, so this is a best effort.
    private static async Task<byte[]?> Read(HttpContent content, CancellationToken cancel)
    {
        using Stream stream = await content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var kept = new MemoryStream();
        byte[] buffer = new byte[8192];
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
            {
                if (kept.Length + read > LargestAnswer)
                {
                    return null;
                }

                kept.Write(buffer, 0, read);
            }

            return kept.ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
            CryptographicOperations.ZeroMemory(kept.GetBuffer());
        }
    }
}
