using System.Buffers.Text;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Findings;

namespace Toesig.Agent.Core.Update;

/// <summary>
/// What the updater does on a real Windows computer (W35-S15, ADR-0085): the Windows release feed asked with the device credential over
/// the pinned connection; the build downloaded over a connection of its own with no credential, https only, at most 200 MB; every program
/// and library in it checked for a SignPath signature Windows accepts and the agent's version information naming Toesig and the version
/// offered; the agent in it run as <c>Toesig.Agent.exe version</c>; and the restart handed to the running agent.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsUpdateSteps(
    LaunchConfiguration where,
    CredentialStore store,
    HttpMessageInvoker pinned,
    HttpMessageInvoker download,
    Version running,
    Func<bool> inMembership,
    Action restart,
    Action<string> log) : IUpdateSteps
{
    /// <summary>The feed's path for this platform's build.</summary>
    public const string FeedPath = "api/agent/release?platform=windows-x64";

    /// <summary>How long a download may take.</summary>
    public static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(30);

    /// <summary>How long the health check waits for the new agent to say its version.</summary>
    public static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(30);

    private bool _saidNotWindows;

    public Version Running { get; } = running;

    public bool InMembership() => inMembership();

    public async Task<(bool Read, OfferedRelease? Release)> FeedAsync()
    {
        if (store.Load(where, out _, out byte[]? secret) != CredentialState.Kept || secret is null)
        {
            if (secret is not null)
            {
                CryptographicOperations.ZeroMemory(secret);
            }

            return (true, null);
        }

        try
        {
            using var within = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(where.Server, FeedPath));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Base64Url.EncodeToString(secret));
            using HttpResponseMessage response = await pinned.SendAsync(request, within.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength is > 16 * 1024)
            {
                return (false, null);
            }

            byte[] body = await response.Content.ReadAsByteArrayAsync(within.Token).ConfigureAwait(false);
            if (body.Length > 16 * 1024 || !ReleaseFeed.TryRead(body, out OfferedRelease? release))
            {
                return (false, null);
            }

            // A Windows build is a zip; anything else (the Mac's package, from a server that does not yet tell platforms apart) is not offered.
            if (release is not null && !release.Url.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                if (!_saidNotWindows)
                {
                    log("the release feed offers a build that is not a Windows one, so it is not taken");
                    _saidNotWindows = true;
                }

                return (true, null);
            }

            return (true, release);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    public async Task<string?> DownloadAsync(OfferedRelease release, string path)
    {
        ArgumentNullException.ThrowIfNull(release);
        using var within = new CancellationTokenSource(DownloadTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, release.Url);
        using HttpResponseMessage response = await download.SendAsync(request, within.Token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return $"the download answered {(int)response.StatusCode}";
        }

        if (response.RequestMessage?.RequestUri is { } final && final.Scheme != Uri.UriSchemeHttps)
        {
            return "the download was sent somewhere that is not https";
        }

        if (response.Content.Headers.ContentLength is > ReleasePackage.LargestDownload)
        {
            return "the download is larger than allowed";
        }

        await using Stream from = await response.Content.ReadAsStreamAsync(within.Token).ConfigureAwait(false);
        await using var to = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await from.ReadAsync(buffer, within.Token).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > ReleasePackage.LargestDownload)
            {
                return "the download is larger than allowed";
            }

            await to.WriteAsync(buffer.AsMemory(0, read), within.Token).ConfigureAwait(false);
        }

        return null;
    }

    public string? Signature(string folder, Version version) => SignatureOf(folder, version, SelfSignature.Check);

    /// <summary>The check, with the signature reader given: for the tests, which have no signed build.</summary>
    internal static string? SignatureOf(string folder, Version version, Func<IEnumerable<string>, string> signatures)
    {
        ArgumentNullException.ThrowIfNull(version);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        string[] signed = [.. Directory.EnumerateFiles(folder, "*", options).Where(file => Path.GetExtension(file).ToLowerInvariant() is ".exe" or ".dll")];
        string status = signatures(signed);
        if (status != "valid")
        {
            return $"its programs and libraries are not all signed by the SignPath Foundation as Windows accepts ({status})";
        }

        // Every program and library of Toesig's own names Toesig and the version offered in its signed version information, so an older
        // signed library, or another SignPath project's, renamed into the build is refused.
        foreach (string own in signed.Where(file => Path.GetFileName(file).StartsWith("Toesig.", StringComparison.OrdinalIgnoreCase)))
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(own);
            if (info.ProductName != "Toesig" || info.ProductVersion?.Split('+')[0] != version.ToString(3))
            {
                return $"{Path.GetFileName(own)}'s version information does not name Toesig and the version offered";
            }
        }

        return File.Exists(Path.Combine(folder, "Toesig.Agent.exe")) ? Settings(folder) : "it does not hold the agent's program";
    }

    /// <summary>
    /// The build's settings, which are not signed: a runtime configuration that turns startup hooks on or adds probing paths, or a
    /// dependency list naming a library outside the folder, would load code the signature check never saw, so either is refused.
    /// </summary>
    internal static string? Settings(string folder)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string file in Directory.EnumerateFiles(folder, "*.json", options))
        {
            string name = Path.GetFileName(file);
            if (!name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase))
            {
                return $"it holds a settings file the runtime does not use ({name})";
            }

            bool outside;
            try
            {
                // Read with duplicate names refused: the runtime's own reader takes the first of two, .NET's the last, so a second copy could
                // hide what the runtime would act on.
                using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(file), new System.Text.Json.JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 32 });
                outside = name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) ? RuntimeLoadsOutside(document.RootElement) : DependenciesReachOutside(document.RootElement);
            }
            catch (System.Text.Json.JsonException)
            {
                outside = true;
            }

            if (outside)
            {
                return $"its {name} would load code from outside what was checked";
            }
        }

        return null;
    }

    // What a genuine build's runtime configuration holds, and nothing else: any other option (probing paths, a startup hook by either
    // spelling, a search directory) could load code the signatures never covered, so it is refused, whatever its value.
    private static readonly HashSet<string> _runtimeOptions = new(StringComparer.Ordinal) { "tfm", "framework", "frameworks", "includedFrameworks", "configProperties" };

    private static readonly Dictionary<string, System.Text.Json.JsonValueKind> _configProperties = new(StringComparer.Ordinal)
    {
        ["System.Globalization.Invariant"] = System.Text.Json.JsonValueKind.True,
        ["System.Globalization.PredefinedCulturesOnly"] = System.Text.Json.JsonValueKind.True,
        ["System.Reflection.Metadata.MetadataUpdater.IsSupported"] = System.Text.Json.JsonValueKind.False,
        ["System.Runtime.Serialization.EnableUnsafeBinaryFormatterSerialization"] = System.Text.Json.JsonValueKind.False,
        ["System.StartupHookProvider.IsSupported"] = System.Text.Json.JsonValueKind.False,
        ["CSWINRT_USE_WINDOWS_UI_XAML_PROJECTIONS"] = System.Text.Json.JsonValueKind.False,
    };

    private static bool RuntimeLoadsOutside(System.Text.Json.JsonElement root)
    {
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object || root.EnumerateObject().Any(property => property.Name != "runtimeOptions")
            || !root.TryGetProperty("runtimeOptions", out System.Text.Json.JsonElement options) || options.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            return true;
        }

        if (options.EnumerateObject().Any(property => !_runtimeOptions.Contains(property.Name)))
        {
            return true;
        }

        return options.TryGetProperty("configProperties", out System.Text.Json.JsonElement properties)
            && (properties.ValueKind != System.Text.Json.JsonValueKind.Object
                || properties.EnumerateObject().Any(property => !_configProperties.TryGetValue(property.Name, out System.Text.Json.JsonValueKind kind) || property.Value.ValueKind != kind));
    }

    // A dependency list any of whose names or values, read as the runtime reads them, is rooted, holds a drive or stream colon, or steps
    // out of the folder with a ".." part.
    private static bool DependenciesReachOutside(System.Text.Json.JsonElement element) => element.ValueKind switch
    {
        System.Text.Json.JsonValueKind.Object => element.EnumerateObject().Any(property => Outside(property.Name) || DependenciesReachOutside(property.Value)),
        System.Text.Json.JsonValueKind.Array => element.EnumerateArray().Any(DependenciesReachOutside),
        System.Text.Json.JsonValueKind.String => Outside(element.GetString()!),
        _ => false,
    };

    private static bool Outside(string text) =>
        text.Contains(':', StringComparison.Ordinal) || text.StartsWith('/') || text.StartsWith('\\')
        || text.Split('/', '\\').Any(part => part == "..");

    public async Task<bool> HealthyAsync(string folder, Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var start = new ProcessStartInfo(Path.Combine(folder, "Toesig.Agent.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            WorkingDirectory = folder,
        };
        start.ArgumentList.Add("version");
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("the new agent was not started");
        using var within = new CancellationTokenSource(HealthTimeout);
        try
        {
            string said = await process.StandardOutput.ReadToEndAsync(within.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(within.Token).ConfigureAwait(false);
            return process.ExitCode == 0 && said.Trim() == version.ToString(3);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            return false;
        }
    }

    public void Restart() => restart();
}
