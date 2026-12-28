using System.Buffers.Text;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Findings;

namespace Toesig.Agent.Core.Update;

/// <summary>
/// What the updater does on a real Windows computer (W35-S15, ADR-0085): the Windows release feed asked, for this computer's processor,
/// with the device credential over the pinned connection; the build downloaded over a connection of its own with no credential, https only,
/// at most 200 MB; Toesig's own programs and libraries in it checked for a SignPath signature Windows accepts and for version information
/// naming Toesig and the version offered, and every other file held to the runtime list the build's own signed library carries; the agent
/// in it run as <c>Toesig.Agent.exe version</c>; and the restart handed to the running agent.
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
    /// <summary>
    /// The feed's path for this agent's build: an update is for the processor the agent was built for, so an Arm64 agent asks for Arm64's
    /// and an x64 one for x64's, an x64 agent running on Arm hardware among them.
    /// </summary>
    public static string FeedPath => FeedPathFor(RuntimeInformation.ProcessArchitecture);

    /// <summary>The feed's path for <paramref name="processor"/>'s build.</summary>
    public static string FeedPathFor(Architecture processor) =>
        "api/agent/release?platform=windows-" + (processor == Architecture.Arm64 ? "arm64" : "x64");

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

        // Redirects followed here, five at most and each to https alone, so a hop to anything else is refused before it is asked for and
        // never reaches into the family's own network (the security review of the whole of W35, L8).
        Uri at = release.Url;
        HttpResponseMessage response = await GetAsync(at, within.Token).ConfigureAwait(false);
        for (int hops = 0; IsRedirect(response.StatusCode); hops++)
        {
            Uri? next = response.Headers.Location is { } location ? new Uri(at, location) : null;
            response.Dispose();
            if (next is null || next.Scheme != Uri.UriSchemeHttps)
            {
                return "the download was sent somewhere that is not https";
            }

            if (hops >= MostRedirects)
            {
                return "the download was sent on too many times";
            }

            at = next;
            response = await GetAsync(at, within.Token).ConfigureAwait(false);
        }

        using HttpResponseMessage answered = response;
        return await SaveAsync(answered, path, within.Token).ConfigureAwait(false);
    }

    // One request of the download's, its message disposed once the answer's headers are in; the answer is the caller's.
    private async Task<HttpResponseMessage> GetAsync(Uri at, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, at);
        return await download.SendAsync(request, cancel).ConfigureAwait(false);
    }

    /// <summary>The most redirects a download follows.</summary>
    public const int MostRedirects = 5;

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static async Task<string?> SaveAsync(HttpResponseMessage response, string path, CancellationToken cancel)
    {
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

        await using Stream from = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        await using var to = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await from.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > ReleasePackage.LargestDownload)
            {
                return "the download is larger than allowed";
            }

            await to.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
        }

        return null;
    }

    public string? Signature(string folder, Version version) =>
        SignatureOf(folder, version, SelfSignature.Check, library => RuntimeManifest.ReadFrom(library, RuntimeManifest.ThisProcessor));

    /// <summary>
    /// Toesig's own programs and libraries, and each program's settings, by name exactly: a build lacking one is refused, so a build without
    /// its supervisor or its bridge never becomes the one the supervisor starts.
    /// </summary>
    internal static readonly string[] OwnFiles =
    [
        "Toesig.Agent.exe", "Toesig.Agent.dll", "Toesig.Agent.deps.json", "Toesig.Agent.runtimeconfig.json",
        "Toesig.Supervisor.exe", "Toesig.Supervisor.dll", "Toesig.Supervisor.deps.json", "Toesig.Supervisor.runtimeconfig.json",
        "Toesig.Bridge.exe", "Toesig.Bridge.dll", "Toesig.Bridge.deps.json", "Toesig.Bridge.runtimeconfig.json",
        "Toesig.Agent.Core.dll", "Toesig.Agent.Surfaces.dll",
    ];

    /// <summary>
    /// The check, with the signature reader and the runtime list given: for the tests, which have no signed build. Toesig's own programs and
    /// libraries must all be there, carry the signature Windows accepts from SignPath and name Toesig and the version offered (ADR-0085
    /// decision 4). Then the runtime list is read from the build's own library, the very file whose signature has just been checked; every
    /// other file (the runtime's, and the licences) must be named in it with the same SHA-256, and every file it names must be there.
    /// SignPath signs only Toesig's files, so this is how the runtime's Microsoft-signed files are bound to a signature of Toesig's: a feed
    /// that is not the school's own cannot swap in another or an older one. The build holds no folder and nothing Windows reads through to
    /// somewhere else, and its settings load nothing from outside.
    /// </summary>
    internal static string? SignatureOf(string folder, Version version, Func<IEnumerable<string>, string> signatures, Func<string, RuntimeManifest?> runtimeOf)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(runtimeOf);
        var everything = new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = false };
        if (Directory.EnumerateDirectories(folder, "*", everything).Any())
        {
            return "it holds a folder of its own";
        }

        string[] files = [.. Directory.EnumerateFiles(folder, "*", everything)];
        if (files.Any(file => File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)))
        {
            return "it holds a file Windows reads through to somewhere else";
        }

        string[] own = [.. files.Where(file => Own(Path.GetFileName(file)))];
        string? lacking = OwnFiles.FirstOrDefault(name => !own.Any(file => Path.GetFileName(file) == name));
        if (lacking is not null)
        {
            return $"it lacks a file of Toesig's own ({lacking})";
        }

        string[] signed = [.. own.Where(file => Path.GetExtension(file) is ".exe" or ".dll")];
        string status = signatures(signed);
        if (status != "valid")
        {
            return $"its programs and libraries are not all signed by the SignPath Foundation as Windows accepts ({status})";
        }

        // Every program and library of Toesig's own names Toesig and the version offered in its signed version information, so an older
        // signed library, or another SignPath project's, renamed into the build is refused.
        foreach (string mine in signed)
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(mine);
            if (info.ProductName != "Toesig" || info.ProductVersion?.Split('+')[0] != version.ToString(3))
            {
                return $"{Path.GetFileName(mine)}'s version information does not name Toesig and the version offered";
            }
        }

        // The list from the library whose signature was checked, found by its exact name among the files signed.
        if (runtimeOf(signed.First(file => Path.GetFileName(file) == "Toesig.Agent.Core.dll")) is not { } runtime)
        {
            return "its library does not carry the runtime list it should";
        }

        foreach (string file in files.Where(file => !Own(Path.GetFileName(file))))
        {
            string name = Path.GetFileName(file);
            if (!runtime.Files.TryGetValue(name, out string? expected))
            {
                return $"it holds a file that is neither Toesig's nor in its runtime list ({name})";
            }

            using FileStream stream = File.OpenRead(file);
            if (Convert.ToHexStringLower(SHA256.HashData(stream)) != expected)
            {
                return $"{name} is not the runtime's file its list names";
            }
        }

        string? missing = runtime.Files.Keys.FirstOrDefault(name => !File.Exists(Path.Combine(folder, name)));
        return missing is not null ? $"it lacks a file of its runtime ({missing})" : Settings(folder);
    }

    // Toesig's own files: its programs and libraries (their symbols inside them, under their signature) and each program's settings, which
    // the settings check reads. Everything else, the runtime's files and the licences, is held to the list.
    private static bool Own(string name) =>
        name.StartsWith("Toesig.", StringComparison.Ordinal)
        && (Path.GetExtension(name) is ".exe" or ".dll" || name.EndsWith(".deps.json", StringComparison.Ordinal) || name.EndsWith(".runtimeconfig.json", StringComparison.Ordinal));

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

    // What a genuine build's runtime configuration holds, and nothing else: the runtime it carries, its target and its properties. Any
    // other option (probing paths, a startup hook by either spelling, a search directory, a machine-wide runtime asked for) could load code
    // the signatures never covered, or find none, so it is refused, whatever its value.
    private static readonly HashSet<string> _runtimeOptions = new(StringComparer.Ordinal) { "tfm", "includedFrameworks", "configProperties" };

    private static readonly Dictionary<string, System.Text.Json.JsonValueKind> _configProperties = new(StringComparer.Ordinal)
    {
        ["System.GC.Concurrent"] = System.Text.Json.JsonValueKind.False,
        ["System.Globalization.Invariant"] = System.Text.Json.JsonValueKind.True,
        ["System.Globalization.PredefinedCulturesOnly"] = System.Text.Json.JsonValueKind.True,
        ["System.Reflection.Metadata.MetadataUpdater.IsSupported"] = System.Text.Json.JsonValueKind.False,
        ["System.Runtime.Serialization.EnableUnsafeBinaryFormatterSerialization"] = System.Text.Json.JsonValueKind.False,
        ["System.Runtime.TieredCompilation"] = System.Text.Json.JsonValueKind.False,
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

        // A build carries its own runtime and names it (ADR-0085 as amended): one that asked for a machine-wide runtime would find none,
        // since the package's host looks only in its own folder, and a family would meet Windows' own dialog instead of Toesig.
        if (!options.TryGetProperty("includedFrameworks", out System.Text.Json.JsonElement included) || included.ValueKind != System.Text.Json.JsonValueKind.Array || included.GetArrayLength() == 0)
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

    public Task<bool> HealthyAsync(string folder, Version version) => HealthyAt(folder, version);

    /// <summary>The health check itself (ADR-0085 decision 6): the build's agent run as <c>Toesig.Agent.exe version</c> says the version offered.</summary>
    internal static async Task<bool> HealthyAt(string folder, Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var start = new ProcessStartInfo(Path.Combine(folder, "Toesig.Agent.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = folder,
        };

        // A build whose runtime cannot start says so by its exit, never by a dialog of Windows' own on the family's screen.
        start.Environment["DOTNET_DISABLE_GUI_ERRORS"] = "1";
        start.ArgumentList.Add("version");
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("the new agent was not started");
        using var within = new CancellationTokenSource(HealthTimeout);
        try
        {
            // Both streams read together, so a build that writes a great deal of either cannot stall the check on a full pipe; what it says
            // of a failure is not kept, since its exit says it.
            Task<string> failure = process.StandardError.ReadToEndAsync(within.Token);
            string said = await process.StandardOutput.ReadToEndAsync(within.Token).ConfigureAwait(false);
            _ = await failure.ConfigureAwait(false);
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
