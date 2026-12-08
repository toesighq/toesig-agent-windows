using System.Text.Json;

namespace Toesig.Agent.Core.Theme;

/// <summary>The school's branding as kept: its name, colours, whether it has a logo and the logo itself, and what the server called it.</summary>
public sealed record ThemeTokens(string DisplayName, string AccentColour, string ForegroundColour, bool HasLogo, int Version, string? ETag, byte[]? Logo);

/// <summary>
/// The school's branding kept on this computer (W35-S6-AC3), so the indicator carries it offline and is never held up by the network:
/// two files for each school in the agent's own folder, the tokens and the logo, each written whole and then moved into place. The tokens
/// carry the school they were fetched for, and are read only for that school (as W18-S8-AC6 on macOS), so a computer enrolled with another
/// school never names the old one, and an agent still running for the old school never writes over the new one's. Every read checks them again by the branding's rules, reading no more than the rules allow, so a file damaged or
/// edited by hand is read as no branding, never shown as it is.
/// </summary>
public sealed class ThemeCache(string folder, Guid tenant)
{
    // A pair of files for each school (W35-S22-AC10, as W18-S8-AC6 on macOS): an agent still running for the school this computer was
    // enrolled with before can never write over the branding setup kept for the new one, so the new school's preview never loses it.
    private readonly string _tokens = Path.Combine(folder, $"theme-{tenant:D}.json");
    private readonly string _logo = Path.Combine(folder, $"theme-{tenant:D}-logo.bin");

    /// <summary>The tokens' file, for the tests.</summary>
    internal string TokensPath => _tokens;

    /// <summary>The logo's file, for the tests.</summary>
    internal string LogoPath => _logo;

    /// <summary>Where the agent keeps it: <c>%LOCALAPPDATA%\Toesig</c>.</summary>
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Toesig");

    /// <summary>The school this cache is read for.</summary>
    public Guid Tenant => tenant;

    /// <summary>
    /// The branding kept for this school, or null when there is none, it was kept for another school or it breaks a rule. A logo the
    /// tokens promise but that is missing or broken is left out, and so is the ETag, so the next refresh fetches the logo again.
    /// </summary>
    public ThemeTokens? Read()
    {
        try
        {
            if (Bounded(_tokens, ThemeBranding.MaximumTokensBytes) is not { } bytes)
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(bytes);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !Guid.TryParse(Text(root, "tenantId"), out Guid owner) || owner != tenant)
            {
                return null;
            }

            string? name = ThemeBranding.CleanedName(Text(root, "displayName"));
            string? accent = Text(root, "accentColour"), foreground = Text(root, "foregroundColour");
            if (name is null || !ThemeBranding.IsReadable(accent, foreground))
            {
                return null;
            }

            bool hasLogo = root.TryGetProperty("hasLogo", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;
            int version = root.TryGetProperty("version", out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;
            byte[]? logo = hasLogo ? Logo() : null;
            string? etag = hasLogo && logo is null ? null : Text(root, "etag");
            return new ThemeTokens(name, accent!, foreground!, logo is not null, version, etag, logo);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Keeps <paramref name="tokens"/> for this school in place of whatever was kept, each file written whole before it replaces the old
    /// one, the logo first and the tokens last.
    /// </summary>
    public void Write(ThemeTokens tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        Directory.CreateDirectory(Path.GetDirectoryName(_tokens)!);
        if (tokens.Logo is { } logo)
        {
            Replace(_logo, logo);
        }
        else if (File.Exists(_logo))
        {
            File.Delete(_logo);
        }

        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("tenantId", tenant.ToString("D"));
            writer.WriteString("displayName", tokens.DisplayName);
            writer.WriteString("accentColour", tokens.AccentColour);
            writer.WriteString("foregroundColour", tokens.ForegroundColour);
            writer.WriteBoolean("hasLogo", tokens.Logo is not null);
            writer.WriteNumber("version", tokens.Version);
            if (tokens.ETag is { } etag)
            {
                writer.WriteString("etag", etag);
            }

            writer.WriteEndObject();
        }

        Replace(_tokens, body.ToArray());
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void Replace(string path, byte[] bytes)
    {
        string temporary = path + ".new";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, overwrite: true);
    }

    // A file read through one handle, at most the limit: null when it is missing or longer, however it grows while it is read.
    private static byte[]? Bounded(string path, int limit)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > limit)
        {
            return null;
        }

        // One byte more than the length the handle reported: a file that grew while it was read is not read whole, so it is no file.
        int length = (int)stream.Length;
        byte[] buffer = new byte[length + 1];
        int read = 0;
        while (read < buffer.Length)
        {
            int got = stream.Read(buffer, read, buffer.Length - read);
            if (got == 0)
            {
                break;
            }

            read += got;
        }

        return read > length ? null : buffer[..read];
    }

    // The logo kept, only while it still meets every rule it met when it was fetched.
    private byte[]? Logo()
    {
        byte[]? bytes = Bounded(_logo, ThemeBranding.MaximumLogoBytes);
        return bytes is not null && ThemeBranding.LooksLikeLogo(bytes) && ThemeBranding.LogoDimensions(bytes) is { } size && ThemeBranding.IsWithinPixelCap(size.Width, size.Height)
            ? bytes
            : null;
    }
}
