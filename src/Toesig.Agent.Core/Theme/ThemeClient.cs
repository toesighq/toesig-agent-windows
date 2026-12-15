using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Text.Json;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;

namespace Toesig.Agent.Core.Theme;

/// <summary>What one refresh of the school's branding came to.</summary>
public enum ThemeRefresh
{
    /// <summary>New branding was fetched and kept.</summary>
    Updated,

    /// <summary>The server said nothing changed (304): the cache is current, at the cost of a few bytes.</summary>
    Current,

    /// <summary>Nothing was asked: the agent is not enrolled, so it has no credential to ask with.</summary>
    NotEnrolled,

    /// <summary>The server's answer could not be used; the branding kept stays as it was.</summary>
    Kept,
}

/// <summary>
/// Fetches the school's branding for the indicator (W35-S6-AC3, as the macOS agent's ThemeClient): <c>/api/agent/theme</c> with the device
/// credential, at the start and then hourly, with the ETag kept so an unchanged theme costs a few bytes; the logo from
/// <c>/api/agent/theme/logo</c> only when the tokens say there is one. Each request has 20 seconds, its body included. Never on the
/// indicator's path: it refreshes the cache, and the indicator reads the cache. Anything the server sends that breaks a rule leaves the
/// cache as it was, and is said. A logo that could not be fetched is kept without its ETag, so the next refresh asks for it again (as
/// W21-S4-AC3 on macOS); one that was refused keeps the ETag, as asking again would bring the same refusal.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ThemeClient(LaunchConfiguration where, CredentialStore store, ThemeCache cache, HttpMessageInvoker http, Action<string>? log = null)
{
    /// <summary>How often the branding is asked for after the first time.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    /// <summary>The longest ETag kept; a longer one is not kept, and the next refresh asks without it.</summary>
    public const int MaximumETagCharacters = 256;

    /// <summary>How long one request may take, its body included, before it is given up (as macOS's 20 seconds).</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Refreshes now, then every hour until <paramref name="stop"/>; nothing a refresh meets ends it.</summary>
    public async Task RunAsync(TimeProvider time, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(time);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await RefreshAsync(stop).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                log?.Invoke($"the school's branding could not be refreshed ({error.GetType().Name}); the branding kept stays");
            }

            try
            {
                await Task.Delay(Interval, time, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One refresh; never throws for what the server or the network does.</summary>
    public async Task<ThemeRefresh> RefreshAsync(CancellationToken cancel = default)
    {
        if (store.Load(where, out _, out byte[]? secret) != CredentialState.Kept || secret is null)
        {
            return ThemeRefresh.NotEnrolled;
        }

        ThemeTokens? kept = cache.Read();
        try
        {
            (HttpStatusCode status, byte[]? body, string? etag) = await GetAsync("api/agent/theme", secret, kept?.ETag, ThemeBranding.MaximumTokensBytes, cancel).ConfigureAwait(false);
            if (status == HttpStatusCode.NotModified && kept is not null)
            {
                return ThemeRefresh.Current;
            }

            if (status != HttpStatusCode.OK || body is null)
            {
                log?.Invoke($"the school's branding was not fetched ({(int)status}); the branding kept stays");
                return ThemeRefresh.Kept;
            }

            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                log?.Invoke("the school's branding is not an object; the branding kept stays");
                return ThemeRefresh.Kept;
            }

            string? name = ThemeBranding.CleanedName(Text(root, "displayName"));
            string? accent = Text(root, "accentColour"), foreground = Text(root, "foregroundColour");
            if (name is null)
            {
                log?.Invoke("the school's name is empty or too long once control characters are removed; the branding kept stays");
                return ThemeRefresh.Kept;
            }

            if (!ThemeBranding.IsReadable(accent, foreground))
            {
                log?.Invoke("the school's colours are not a readable pair (each #rrggbb, the text at least 4.5 to 1 on the accent); the branding kept stays");
                return ThemeRefresh.Kept;
            }

            bool hasLogo = root.TryGetProperty("hasLogo", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;
            int version = root.TryGetProperty("version", out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;
            (byte[]? logo, bool fetched) = hasLogo ? await LogoAsync(secret, cancel).ConfigureAwait(false) : (null, true);

            // A logo that could not be fetched this time is not a logo taken away: the one kept stays (checked again as it is read), without
            // the ETag, so the next refresh asks again. Until 2026-12-15 one failed fetch removed it (the independent review, W35-S18-AC6, R1-4).
            if (logo is null && !fetched && cache.Read() is { Logo: { } keptLogo })
            {
                logo = keptLogo;
            }

            cache.Write(new ThemeTokens(name, accent!, foreground!, logo is not null, version, fetched ? etag : null, logo));
            log?.Invoke($"the school's branding is kept, {(logo is not null ? "with" : "without")} a logo");
            return ThemeRefresh.Updated;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException or UnauthorizedAccessException or InvalidOperationException)
        {
            string why = error is OperationCanceledException && !cancel.IsCancellationRequested ? "it took too long" : error.GetType().Name;
            log?.Invoke($"the school's branding could not be refreshed ({why}); the branding kept stays");
            return ThemeRefresh.Kept;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // The logo, only when it is a PNG or JPEG within the bytes and the pixels allowed, measured before anything decodes it; and whether it
    // was fetched at all, so a failure to fetch is asked again and a refusal is not. WebP passes the branding's rules but Windows has no
    // decoder for it here, so it is refused and said, never kept to be dropped silently.
    private async Task<(byte[]? Logo, bool Fetched)> LogoAsync(byte[] secret, CancellationToken cancel)
    {
        HttpStatusCode status;
        byte[]? bytes;
        try
        {
            (status, bytes, _) = await GetAsync("api/agent/theme/logo", secret, null, ThemeBranding.MaximumLogoBytes, cancel).ConfigureAwait(false);
        }
        catch (Exception error) when ((error is HttpRequestException or IOException or OperationCanceledException) && !cancel.IsCancellationRequested)
        {
            // Not while the agent is stopping: then the refresh as a whole is given up, and nothing is written.
            string why = error is OperationCanceledException ? "it took too long" : error.GetType().Name;
            log?.Invoke($"the school's logo was not fetched ({why}); the name and colours are kept without it, and the logo is asked for again");
            return (null, false);
        }

        if (status == HttpStatusCode.RequestEntityTooLarge)
        {
            log?.Invoke("the school's logo is past 512 KiB; the name and colours are kept without it");
            return (null, true);
        }

        if (status != HttpStatusCode.OK || bytes is null)
        {
            log?.Invoke($"the school's logo was not fetched ({(int)status}); the name and colours are kept without it, and the logo is asked for again");
            return (null, false);
        }

        if (!ThemeBranding.LooksLikeLogo(bytes) || ThemeBranding.LogoDimensions(bytes) is not { } size || !ThemeBranding.IsWithinPixelCap(size.Width, size.Height))
        {
            log?.Invoke("the school's logo is not a PNG, JPEG or WebP within the size allowed; the name and colours are kept without it");
            return (null, true);
        }

        if (bytes.AsSpan().StartsWith("RIFF"u8))
        {
            log?.Invoke("the school's logo is a WebP, which the Windows indicator cannot draw; the name and colours are kept without it");
            return (null, true);
        }

        return (bytes, true);
    }

    // A GET with the credential, within the request's time, the body read to at most the limit; a longer body is no body.
    private async Task<(HttpStatusCode Status, byte[]? Body, string? ETag)> GetAsync(string path, byte[] secret, string? etag, int limit, CancellationToken cancel)
    {
        using var within = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        within.CancelAfter(RequestTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(where.Server, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Base64Url.EncodeToString(secret));
        if (etag is not null && EntityTagHeaderValue.TryParse(etag, out EntityTagHeaderValue? tag))
        {
            request.Headers.IfNoneMatch.Add(tag);
        }

        using HttpResponseMessage response = await http.SendAsync(request, within.Token).ConfigureAwait(false);
        // An ETag longer than any a server needs is not kept, so it can never make the tokens kept too long to read back.
        string? received = response.Headers.ETag?.ToString() is { Length: <= MaximumETagCharacters } given ? given : null;
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return (response.StatusCode, null, received);
        }

        if (response.Content.Headers.ContentLength is > 0 and var declared && declared > limit)
        {
            return (HttpStatusCode.RequestEntityTooLarge, null, received);
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(within.Token).ConfigureAwait(false);
        byte[] buffer = new byte[limit + 1];
        int read = 0;
        while (read < buffer.Length)
        {
            int got = await stream.ReadAsync(buffer.AsMemory(read), within.Token).ConfigureAwait(false);
            if (got == 0)
            {
                break;
            }

            read += got;
        }

        return read > limit ? (HttpStatusCode.RequestEntityTooLarge, null, received) : (HttpStatusCode.OK, buffer[..read], received);
    }
}
