using System.Buffers.Text;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Core.Transport;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S6-AC3) The school's branding on the indicator (as W1-S1-AC4 and W21-S4 on macOS): the macOS agent's rules for the name, the
/// colours' contrast and the logo's bytes and pixels, the logo measured from its own header before anything decodes it; the branding kept
/// on this computer for one school only, for use offline, and checked again on every read; and fetched with the device credential, the
/// ETag making an unchanged theme cost a few bytes, anything that breaks a rule leaving the branding kept as it was.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ThemeTests
{
    private static readonly Guid _tenant = Guid.NewGuid();

    public static void Run(Harness h)
    {
        Branding(h);
        string folder = Path.Combine(Path.GetTempPath(), "toesig-theme-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Cache(h, folder);
            OnTheIndicator(h, folder);
#if TOESIG_DEVELOPMENT
            Fetched(h, folder);
#endif
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Branding(Harness h)
    {
        h.Section("the school's name, colours and logo by the macOS agent's rules (W35-S6-AC3)");

        h.Equal(ThemeBranding.CleanedName("  Ridge\tHigh\u200B\n School "), "Ridge High School", "a name's control and invisible characters go and its spaces close up");
        h.Expect(ThemeBranding.CleanedName("\u200B \t") is null && ThemeBranding.CleanedName("") is null, "a name of nothing visible is no name");
        h.Expect(ThemeBranding.CleanedName("\u3164\u115F\uFFA0") is null && ThemeBranding.CleanedName("\u2800 \u034F\uFE0F") is null, "nor one of only Hangul fillers, the Braille blank, a joiner or a variation selector, which draw nothing");
        h.Expect(ThemeBranding.CleanedName(new string('a', 120)) is not null && ThemeBranding.CleanedName(new string('a', 121)) is null, "120 characters are allowed and 121 are not");
        h.Expect(ThemeBranding.Contrast("#000000", "#ffffff") is > 20.9 and < 21.1, "black on white is 21 to 1, as WCAG measures it");
        h.Expect(ThemeBranding.IsReadable("#1a4d8f", "#ffffff") && !ThemeBranding.IsReadable("#ffff00", "#ffffff"), "white on a dark blue is readable and white on yellow is not");
        h.Expect(ThemeBranding.Rgb("#12345") is null && ThemeBranding.Rgb("#gg0000") is null && ThemeBranding.Rgb("123456") is null, "a colour is only #rrggbb");

        byte[] png = Png(40, 20);
        h.Expect(ThemeBranding.LooksLikeLogo(png) && ThemeBranding.LogoDimensions(png) == (40, 20), "a PNG is measured from its header: 40 by 20");
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x00, 0x30, 0x00, 0x50, 0x03];
        h.Expect(ThemeBranding.LogoDimensions(jpeg) == (80, 48), "a JPEG is measured from its frame header past the segments before it: 80 by 48");
        h.Expect(ThemeBranding.LogoDimensions(WebP("VP8X")) == (100, 50), "a WebP is measured from its extended header: 100 by 50");
        h.Expect(ThemeBranding.LogoDimensions(WebP("VP8L")) == (100, 50), "from its lossless header");
        h.Expect(ThemeBranding.LogoDimensions(WebP("VP8 ")) == (100, 50), "and from its lossy one");
        h.Expect(!ThemeBranding.LooksLikeLogo("GIF89a"u8) && ThemeBranding.LogoDimensions("not an image"u8) is null, "anything else is no logo");
        h.Expect(ThemeBranding.IsWithinPixelCap(2048, 2048) && !ThemeBranding.IsWithinPixelCap(2049, 2048) && !ThemeBranding.IsWithinPixelCap(4097, 1) && !ThemeBranding.IsWithinPixelCap(0, 10), "at most 2,048 by 2,048 in all, no side over 4,096, at least a pixel");
    }

    private static void Cache(Harness h, string folder)
    {
        h.Section("the branding is kept on this computer for one school, for use offline, and checked again on every read (W35-S6-AC3)");

        string place = Path.Combine(folder, "cache");
        var cache = new ThemeCache(place, _tenant);
        h.Expect(cache.Read() is null, "nothing kept, no branding");
        byte[] logo = Png(64, 32);
        cache.Write(new ThemeTokens("Ridge High", "#1a4d8f", "#ffffff", true, 3, "\"v3\"", logo));
        ThemeTokens? kept = cache.Read();
        h.Expect(kept is { DisplayName: "Ridge High", AccentColour: "#1a4d8f", HasLogo: true, Version: 3, ETag: "\"v3\"" } && kept.Logo!.SequenceEqual(logo), "what was kept is read back whole, the logo with it");
        h.Expect(new ThemeCache(place, Guid.NewGuid()).Read() is null, "and only for the school it was kept for: enrolled with another, the old school is never named");

        string tokens = cache.TokensPath;
        string stamp = "\"tenantId\":\"" + _tenant.ToString("D") + "\",";
        File.WriteAllText(tokens, "{" + stamp + "\"displayName\":\"Ridge High\",\"accentColour\":\"#ffff00\",\"foregroundColour\":\"#ffffff\",\"hasLogo\":false}");
        h.Expect(cache.Read() is null, "a file edited to an unreadable pair is read as no branding, never shown");
        File.WriteAllText(tokens, "{\"displayName\":\"Ridge High\",\"accentColour\":\"#1a4d8f\",\"foregroundColour\":\"#ffffff\",\"hasLogo\":false}");
        h.Expect(cache.Read() is null, "and one that names no school is no branding");
        File.WriteAllText(tokens, "[]");
        h.Expect(cache.Read() is null, "a file that is not an object is no branding, never a fault");
        File.WriteAllText(tokens, "{" + stamp + "\"displayName\":\"Ridge High\",\"accentColour\":\"#1a4d8f\",\"foregroundColour\":\"#ffffff\",\"version\":\"seven\"}");
        h.Expect(cache.Read() is { Version: 0 }, "a version that is not a number is no version, never a fault");
        File.WriteAllBytes(tokens, new byte[ThemeBranding.MaximumTokensBytes + 1]);
        h.Expect(cache.Read() is null, "tokens past 16 KiB are not read");

        cache.Write(new ThemeTokens("Ridge High", "#1a4d8f", "#ffffff", true, 4, "\"v4\"", logo));
        File.WriteAllBytes(cache.LogoPath, Encoding.ASCII.GetBytes("not an image at all"));
        h.Expect(cache.Read() is { HasLogo: false, Logo: null, DisplayName: "Ridge High", ETag: null }, "a logo file replaced by something that is not an image is left out, the name and colours kept, and the ETag dropped so the logo is fetched again");
        File.Delete(cache.LogoPath);
        h.Expect(cache.Read() is { HasLogo: false, ETag: null }, "and so is a logo file taken away");
        cache.Write(new ThemeTokens("Ridge High", "#1a4d8f", "#ffffff", false, 5, "\"v5\"", null));
        h.Expect(cache.Read() is { HasLogo: false, ETag: "\"v5\"" } && !File.Exists(cache.LogoPath), "a theme without a logo keeps its ETag, and no logo file is left");

        // @ac(W35-S22-AC10) Re-enrolled with another school while the agent for the old one still runs (W18-S8-AC6): setup keeps the new
        // school's branding and the old agent refreshes its own after it, in the same folder.
        h.Section("re-enrolled with another school while the old school's agent still runs, neither school's branding is written over (W35-S22-AC10, as W18-S8-AC6)");
        var newSchool = new ThemeCache(place, Guid.NewGuid());
        newSchool.Write(new ThemeTokens("Valley Primary", "#2f6f4e", "#ffffff", true, 1, "\"n1\"", logo));
        cache.Write(new ThemeTokens("Ridge High", "#1a4d8f", "#ffffff", false, 6, "\"v6\"", null));
        h.Expect(newSchool.Read() is { DisplayName: "Valley Primary", HasLogo: true, ETag: "\"n1\"" }, "the new school's branding, kept by setup, is still there after the old agent's refresh: its preview is never left without it");
        h.Expect(cache.Read() is { DisplayName: "Ridge High", HasLogo: false }, "and the old agent reads only its own, never the new school's");
        h.Expect(newSchool.TokensPath != cache.TokensPath && newSchool.LogoPath != cache.LogoPath, "each school's branding in files of its own");
    }

    private static void OnTheIndicator(Harness h, string folder)
    {
        h.Section("the indicator carries the school's branding from the cache, Toesig's own when none is kept (W35-S6-AC3)");

        var cache = new ThemeCache(Path.Combine(folder, "indicator"), _tenant);
        var indicator = new RecordingIndicator();
        var admission = new Admission(Guid.NewGuid(), CaptureScope.FullDesktop, "Grade 9 Mathematics", null);
        new MembershipEffects(indicator, new IdleCapture(), a => AgentSession.Content(cache, a)).ApplyAdmission(admission, [MembershipEffects.IndicatorShow]);
        h.Expect(indicator.Shown is { DisplayName: "Toesig", Notice: IndicatorContent.BrandingUnavailable }, "with nothing kept: Toesig, saying the school's branding is unavailable");
        cache.Write(new ThemeTokens("Ridge High", "#1a4d8f", "#ffffff", true, 1, null, Png(48, 24)));
        new MembershipEffects(indicator, new IdleCapture(), a => AgentSession.Content(cache, a)).ApplyAdmission(admission, [MembershipEffects.IndicatorShow]);
        h.Expect(indicator.Shown is { DisplayName: "Ridge High", AccentColour: "#1a4d8f", Logo: not null, Notice: null } && indicator.Shown.Lines[1] == "Ridge High is supervising this computer", "with the school's kept: its name, colours and logo, the room first");
        new MembershipEffects(indicator, new IdleCapture(), a => AgentSession.Content(new ThemeCache(Path.Combine(folder, "indicator"), Guid.NewGuid()), a)).ApplyAdmission(admission, [MembershipEffects.IndicatorShow]);
        h.Expect(indicator.Shown is { DisplayName: "Toesig", Notice: IndicatorContent.BrandingUnavailable }, "with another school's kept: Toesig's own, never the other school's name");
    }

#if TOESIG_DEVELOPMENT
    private static void Fetched(Harness h, string folder)
    {
        h.Section("the branding is fetched with the device credential, an unchanged one for a few bytes (W35-S6-AC3, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", _tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        var cache = new ThemeCache(Path.Combine(folder, "fetched"), _tenant);
        const string Weak = "W/\"tenant-7\"";
        string tokens = "{\"displayName\":\"Ridge High\",\"accentColour\":\"#1a4d8f\",\"foregroundColour\":\"#ffffff\",\"hasLogo\":true,\"version\":7}";
        byte[] logo = Png(80, 40);
        int calls = 0;
        string answer = "tokens", logoAnswer = "png";
        using var server = new TestHttpsServer(authority.Server, request =>
        {
            Interlocked.Increment(ref calls);
            if (request.Path.EndsWith("/logo", StringComparison.Ordinal))
            {
                return logoAnswer switch
                {
                    "huge" => new ServedAnswer(200, Bytes: [.. logo, .. new byte[ThemeBranding.MaximumLogoBytes]], ContentType: "image/png"),
                    "huge, no length" => new ServedAnswer(200, Bytes: [.. logo, .. new byte[ThemeBranding.MaximumLogoBytes]], ContentType: "image/png", NoLength: true),
                    "unavailable" => new ServedAnswer(503),
                    "held" => new ServedAnswer(0),
                    "webp" => new ServedAnswer(200, Bytes: WebP("VP8X"), ContentType: "image/webp"),
                    _ => new ServedAnswer(200, Bytes: logo, ContentType: "image/png"),
                };
            }

            if (answer == "stalled")
            {
                return new ServedAnswer(200, tokens, ETag: Weak, StallAfterHead: true);
            }

            if (answer == "held")
            {
                return new ServedAnswer(0);
            }

            if (answer == "array")
            {
                return new ServedAnswer(200, "[]", ETag: "W/\"tenant-9\"");
            }

            if (request.Headers.TryGetValue("If-None-Match", out string? sent) && sent == Weak && answer == "tokens")
            {
                return new ServedAnswer(304, ETag: Weak);
            }

            return answer switch
            {
                "bad colours" => new ServedAnswer(200, tokens.Replace("#1a4d8f", "#ffff00", StringComparison.Ordinal), ETag: "W/\"tenant-8\""),
                "long tag" => new ServedAnswer(200, tokens, ETag: "W/\"" + new string('x', ThemeClient.MaximumETagCharacters) + "\""),
                "no logo" => new ServedAnswer(200, tokens.Replace("\"hasLogo\":true", "\"hasLogo\":false", StringComparison.Ordinal), ETag: "W/\"tenant-10\""),
                _ => new ServedAnswer(200, tokens, ETag: Weak),
            };
        });
        using var http = new HttpMessageInvoker(AgentConnections.Handler(where, null, server.Connect));
        var said = new List<string>();
        var client = new ThemeClient(where, store, cache, http, said.Add) { RequestTimeout = TimeSpan.FromMilliseconds(500) };
        ThemeRefresh Refresh() => client.RefreshAsync().GetAwaiter().GetResult();
        void Forget() => File.Delete(cache.TokensPath);

        h.Expect(Refresh() == ThemeRefresh.NotEnrolled && calls == 0, "not enrolled: nothing is asked, there being no credential to ask with");
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        store.Save(where, Guid.NewGuid(), secret);
        h.Expect(Refresh() == ThemeRefresh.Updated && cache.Read() is { DisplayName: "Ridge High", HasLogo: true, ETag: Weak }, "enrolled: the tokens and the logo are fetched and kept, with the server's weak ETag as it sent it");
        string credential = "Bearer " + Base64Url.EncodeToString(secret);
        h.Expect(server.Requests.Count == 2 && server.Requests.All(r => r.Headers.TryGetValue("Authorization", out string? auth) && auth == credential), "each with the device credential kept, and nothing else");
        h.Expect(said.Contains("the school's branding is kept, with a logo"), "and that the branding is kept is said");
        int before = calls;
        h.Expect(Refresh() == ThemeRefresh.Current && calls == before + 1 && server.Requests[^1].Headers.TryGetValue("If-None-Match", out string? asked) && asked == Weak, "the next refresh sends the ETag, and an unchanged theme is one small answer, no logo fetched again");

        answer = "bad colours";
        h.Expect(Refresh() == ThemeRefresh.Kept && cache.Read() is { AccentColour: "#1a4d8f" }, "colours the text cannot be read on are refused, the branding kept as it was");
        h.Expect(said.Any(line => line.Contains("not a readable pair", StringComparison.Ordinal)), "and that is said");
        answer = "array";
        h.Expect(Refresh() == ThemeRefresh.Kept && cache.Read() is { AccentColour: "#1a4d8f" }, "an answer that is not an object is refused, never a fault");

        answer = "tokens";
        logoAnswer = "huge";
        Forget();
        h.Expect(Refresh() == ThemeRefresh.Updated && cache.Read() is { HasLogo: false, Logo: null, ETag: Weak }, "a logo past 512 KiB is refused unread, the name and colours kept without it, and not asked for again");
        logoAnswer = "huge, no length";
        Forget();
        h.Expect(Refresh() == ThemeRefresh.Updated && cache.Read() is { HasLogo: false, Logo: null }, "and so is one that says no length, read no further than 512 KiB");
        logoAnswer = "webp";
        Forget();
        h.Expect(Refresh() == ThemeRefresh.Updated && cache.Read() is { HasLogo: false, ETag: Weak } && said.Any(line => line.Contains("cannot draw", StringComparison.Ordinal)), "a WebP, which Windows cannot draw here, is left out and that is said, and not asked for again");

        logoAnswer = "unavailable";
        Forget();
        h.Expect(Refresh() == ThemeRefresh.Updated && cache.Read() is { HasLogo: false, ETag: null }, "a logo that could not be fetched leaves the name and colours kept without its ETag");
        logoAnswer = "held";
        Forget();
        h.Expect(Refresh() == ThemeRefresh.Updated && cache.Read() is { HasLogo: false, ETag: null } && said.Any(line => line.Contains("logo was not fetched (it took too long)", StringComparison.Ordinal)), "and so does one that never comes, given up on in the request's time and said");
        logoAnswer = "png";
        before = calls;
        h.Expect(Refresh() == ThemeRefresh.Updated && calls == before + 2 && cache.Read() is { HasLogo: true, ETag: Weak }, "so the next refresh asks again, and the logo comes back");

        // @ac(W43-S2-AC8) The independent review before the first release to a family (W35-S18-AC6, R1-4): a logo that could not be fetched took the one kept
        // with it, so after one failed fetch the school's logo left the banner until a later refresh fetched it. The one kept stays, without
        // its ETag, so the next refresh asks again.
        answer = "changed";
        logoAnswer = "unavailable";
        h.Expect(Refresh() == ThemeRefresh.Updated && cache.Read() is { HasLogo: true, ETag: null } stayed && stayed.Logo!.SequenceEqual(logo) && File.Exists(cache.LogoPath), "a logo kept, then a refresh whose fetch of it fails: the logo kept stays, without its ETag, so it is asked for again");
        answer = "tokens";
        logoAnswer = "png";
        h.Expect(Refresh() == ThemeRefresh.Updated && cache.Read() is { HasLogo: true, ETag: Weak }, "and the next refresh fetches it again");

        answer = "no logo";
        h.Expect(Refresh() == ThemeRefresh.Updated && cache.Read() is { HasLogo: false, Logo: null } && !File.Exists(cache.LogoPath), "a theme that loses its logo loses the logo kept");

        answer = "held";
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        h.Expect(Refresh() == ThemeRefresh.Kept && waiting.Elapsed < TimeSpan.FromSeconds(5) && said[^1].Contains("took too long", StringComparison.Ordinal), "a server that never answers is given up on in the request's time, and that is said");

        answer = "stalled";
        waiting.Restart();
        h.Expect(Refresh() == ThemeRefresh.Kept && waiting.Elapsed < TimeSpan.FromSeconds(5) && said[^1].Contains("took too long", StringComparison.Ordinal), "and so is one that sends its head and stalls in the body");
        answer = "long tag";
        h.Expect(Refresh() == ThemeRefresh.Updated && cache.Read() is { ETag: null }, "an ETag longer than any server needs is not kept, so the tokens kept stay short enough to read back");

        answer = "tokens";
        var clock = new TestClock();
        using var stop = new CancellationTokenSource();
        before = calls;
        Task running = client.RunAsync(clock, stop.Token);
        h.Expect(clock.WaitFor(ThemeClient.Interval) && calls > before, "the loop refreshes at once, then waits an hour");
        int first = calls;
        clock.Advance(ThemeClient.Interval);
        h.Expect(clock.WaitFor(ThemeClient.Interval * 2) && calls > first, "and refreshes again when the hour is up");
        stop.Cancel();
        h.Expect(running.Wait(TimeSpan.FromSeconds(5)) && running.IsCompletedSuccessfully, "and ends when it is told to, without a fault");
    }
#endif

    private static byte[] Png(int width, int height)
    {
        using var bitmap = new Bitmap(width, height);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    // A WebP header of each kind for a picture of 100 by 50, as the format's specification lays each one out.
    private static byte[] WebP(string kind)
    {
        byte[] webp = new byte[30];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(webp, 0);
        Encoding.ASCII.GetBytes("WEBP" + kind).CopyTo(webp, 8);
        switch (kind)
        {
            case "VP8X":
                webp[24] = 99;
                webp[27] = 49;
                break;
            case "VP8L":
                webp[20] = 0x2F;
                webp[21] = 99;
                webp[22] = 0x40;
                webp[23] = 12;
                break;
            default:
                webp[23] = 0x9D;
                webp[24] = 0x01;
                webp[25] = 0x2A;
                webp[26] = 100;
                webp[28] = 50;
                break;
        }

        return webp;
    }

    private sealed class RecordingIndicator : IIndicatorSurface
    {
        public IndicatorContent? Shown { get; private set; }

        public bool IsShowing => Shown is not null;

        public void Show(IndicatorContent content) => Shown = content;

        public void Clear() => Shown = null;
    }

    private sealed class IdleCapture : ICaptureControl
    {
        public bool IsCapturing => false;

        public bool StartCapture(HeldMembership held, CaptureScope scope) => false;

        public void StopCapture()
        {
        }
    }
}
