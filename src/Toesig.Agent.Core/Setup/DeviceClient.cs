using System.Buffers.Text;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Core.Setup;

/// <summary>How a call setup makes to the school's server went.</summary>
public enum DeviceAnswer
{
    /// <summary>The server answered as the protocol says.</summary>
    Ok,

    /// <summary>No credential is kept for this server, so there was nothing to ask with.</summary>
    NoCredential,

    /// <summary>The server does not know this computer's credential (401): setup starts again at the code.</summary>
    Unknown,

    /// <summary>The school's half of the disclosure is missing (409): the school must finish it first.</summary>
    SchoolNotReady,

    /// <summary>The disclosure accepted is no longer the current one (409 stale_version): it must be read again.</summary>
    Stale,

    /// <summary>Consent for this student was withdrawn (409 consent_withdrawn): only a new enrolment code from the school can start again.</summary>
    Withdrawn,

    /// <summary>The server's certificate did not validate, or an authority's key matched and it could not be shown not revoked.</summary>
    CertificateRefused,

    /// <summary>The server could not be reached.</summary>
    Unreachable,

    /// <summary>Any other answer, or one not as the protocol says.</summary>
    Failed,

    /// <summary>The server's certificate validated and was not the school's server this copy was set up for (W35-S22-AC11).</summary>
    ServerNotRecognised,

    /// <summary>The connection could not be made secure for a reason below the agent's own check, which refused nothing (W35-S22-AC11).</summary>
    ConnectionNotSetUp,

    /// <summary>No answer within the call's wait, whether or not the server was reached, which is not known (W35-S22-AC10, W55-S2-AC1).</summary>
    TimedOut,
}

/// <summary>The disclosure the server shows now: its version, its text, and whether this student's family has accepted one that stands.</summary>
public sealed record Disclosure(int Version, string Text, bool Accepted);

/// <summary>
/// The calls setup makes with the computer's credential (W35-S8-AC2, AC3, as the macOS agent's SetupRunner): whether the server still knows
/// the computer, the disclosure as the server holds it now, and the family's acceptance of the version that was shown, never a constant.
/// Each call carries the credential as a bearer, follows no redirect, is bounded in time and in what it reads, and never throws for anything
/// the network or the server does. Nothing here is kept: the server's word and the credential say where setup is.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DeviceClient(LaunchConfiguration where, CredentialStore store, HttpMessageInvoker http, Action<string>? log = null, HandshakeVerdicts? verdicts = null)
{
    /// <summary>How long one call may take.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    /// <summary>How long one call of this client's may take: <see cref="RequestTimeout"/>, shorter in the tests.</summary>
    public TimeSpan Wait { get; init; } = RequestTimeout;

    // The most of an answer that is read: a disclosure is text a parent reads, never megabytes.
    private const int LargestAnswer = 256 * 1024;

    /// <summary>Whether the server still knows this computer: Ok, or why not.</summary>
    public async Task<DeviceAnswer> StatusAsync(CancellationToken cancel = default) =>
        (await StatusAndSchoolAsync(cancel).ConfigureAwait(false)).Answer;

    /// <summary>
    /// Whether the server still knows this computer, with the school it says the credential belongs to (W43-S1, D149): null from a server
    /// before W43, or with a school the agent does not take.
    /// </summary>
    public async Task<(DeviceAnswer Answer, Guid? School)> StatusAndSchoolAsync(CancellationToken cancel = default)
    {
        (DeviceAnswer answer, byte[]? body) = await SendAsync(HttpMethod.Get, "api/device/status", null, cancel).ConfigureAwait(false);
        return (answer, answer == DeviceAnswer.Ok ? ReadSchool(body) : null);
    }

    /// <summary>The school a status answer names: a UUID written with hyphens, never the nil one; null for anything else.</summary>
    public static Guid? ReadSchool(byte[]? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("tenantId", out JsonElement tenant) && tenant.ValueKind == JsonValueKind.String
                && Guid.TryParseExact(tenant.GetString(), "D", out Guid school) && school != Guid.Empty
                ? school
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The disclosure as the server holds it now, with whether it is accepted; null with the reason when it could not be read.</summary>
    public async Task<(DeviceAnswer Answer, Disclosure? Disclosure)> DisclosureAsync(CancellationToken cancel = default)
    {
        (DeviceAnswer answer, byte[]? body) = await SendAsync(HttpMethod.Get, "api/device/disclosure", null, cancel).ConfigureAwait(false);
        if (answer != DeviceAnswer.Ok)
        {
            return (answer, null);
        }

        return ReadDisclosure(body) is { } disclosure ? (DeviceAnswer.Ok, disclosure) : (DeviceAnswer.Failed, null);
    }

    /// <summary>The family's acceptance of disclosure <paramref name="version"/>, the one shown, by name and relationship.</summary>
    public async Task<DeviceAnswer> AcceptAsync(string name, string relationship, int version, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(relationship);
        string who = name.Trim(), how = relationship.Trim();
        if (who.Length is 0 or > 200 || how.Length is 0 or > 100)
        {
            return DeviceAnswer.Failed;
        }

        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("acceptedByName", who);
            writer.WriteString("acceptedByRelationship", how);
            writer.WriteNumber("disclosureVersion", version);
            writer.WriteEndObject();
        }

        (DeviceAnswer answer, byte[]? answered) = await SendAsync(HttpMethod.Post, "api/device/consent", body.ToArray(), cancel).ConfigureAwait(false);
        return answer == DeviceAnswer.Ok && !Recorded(answered, version) ? DeviceAnswer.Failed : answer;
    }

    /// <summary>A disclosure answer: an integer version, its text and whether it is accepted; null when it is not as the protocol says.</summary>
    public static Disclosure? ReadDisclosure(byte[]? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            JsonElement root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("version", out JsonElement version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out int number) && number > 0
                && root.TryGetProperty("text", out JsonElement text) && text.ValueKind == JsonValueKind.String && text.GetString() is { Length: > 0 } words
                && root.TryGetProperty("accepted", out JsonElement accepted) && accepted.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? new Disclosure(number, words, accepted.ValueKind == JsonValueKind.True)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A 201 that records the version that was sent; anything else is not taken as an acceptance.
    private static bool Recorded(byte[]? json, int version)
    {
        if (json is null)
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("consent", out JsonElement consent) && consent.ValueKind == JsonValueKind.Object
                && consent.TryGetProperty("disclosureVersion", out JsonElement recorded) && recorded.ValueKind == JsonValueKind.Number
                && recorded.TryGetInt32(out int number) && number == version;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<(DeviceAnswer Answer, byte[]? Body)> SendAsync(HttpMethod method, string path, byte[]? json, CancellationToken cancel)
    {
        if (store.Load(where, out _, out byte[]? secret) != CredentialState.Kept || secret is null)
        {
            return (DeviceAnswer.NoCredential, null);
        }

        using var within = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        within.CancelAfter(Wait);
        try
        {
            using var request = new HttpRequestMessage(method, new Uri(where.Server, path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Base64Url.EncodeToString(secret));
            if (json is not null)
            {
                request.Content = new ByteArrayContent(json);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }

            verdicts?.Forget();
            using HttpResponseMessage response = await http.SendAsync(request, within.Token).ConfigureAwait(false);
            byte[]? body = await Read(response, within.Token).ConfigureAwait(false);
            return (response.StatusCode, body) switch
            {
                (HttpStatusCode.OK or HttpStatusCode.Created, not null) => (DeviceAnswer.Ok, body),
                (HttpStatusCode.Unauthorized, _) => (DeviceAnswer.Unknown, null),
                (HttpStatusCode.Conflict, _) => (Error(body) switch
                {
                    "stale_version" => DeviceAnswer.Stale,
                    "school_fields_missing" => DeviceAnswer.SchoolNotReady,
                    "consent_withdrawn" => DeviceAnswer.Withdrawn,
                    "unknown_device" => DeviceAnswer.Unknown,
                    _ => DeviceAnswer.Failed,
                }, null),
                _ => (DeviceAnswer.Failed, null),
            };
        }
        catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.SecureConnectionError && (verdicts is not null || error.InnerException is AuthenticationException))
        {
            // Which of three it was decides where the parent is sent (W35-S22-AC11, as the Mac's W18-S7-AC2).
            HandshakeFailure failure = HandshakeVerdicts.Of(error, verdicts);
            log?.Invoke($"setup's call was refused because the connection to the school's server could not be made secure ({failure})");
            return (failure switch
            {
                HandshakeFailure.ServerNotRecognised => DeviceAnswer.ServerNotRecognised,
                HandshakeFailure.ConnectionNotSetUp => DeviceAnswer.ConnectionNotSetUp,
                _ => DeviceAnswer.CertificateRefused,
            }, null);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested && within.IsCancellationRequested)
        {
            // The call's own wait ran out: no answer in time, said as that and never as a server that could not be reached (W35-S22-AC10).
            log?.Invoke("setup's call to the school's server was not answered in time");
            return (DeviceAnswer.TimedOut, null);
        }
        catch (Exception error) when ((error is HttpRequestException or OperationCanceledException or IOException) && !cancel.IsCancellationRequested)
        {
            return (DeviceAnswer.Unreachable, null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    private static string? Error(byte[]? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.String
                ? error.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The body, read to at most the limit; a longer one is no body.
    private static async Task<byte[]?> Read(HttpResponseMessage response, CancellationToken cancel)
    {
        if (response.Content.Headers.ContentLength is > LargestAnswer)
        {
            return null;
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        byte[] buffer = new byte[LargestAnswer + 1];
        int read = 0;
        while (read < buffer.Length)
        {
            int got = await stream.ReadAsync(buffer.AsMemory(read), cancel).ConfigureAwait(false);
            if (got == 0)
            {
                break;
            }

            read += got;
        }

        return read > LargestAnswer ? null : buffer[..read];
    }
}
