using System.Runtime.Versioning;
using Toesig.Agent.Core.Install;

namespace Toesig.Agent.Core.Extension;

/// <summary>
/// Where this agent registers the bridge for browsers, if anywhere, decided once at its start (W50-S1-AC4, as the macOS agent decides where
/// it may write browsers' manifests since W48's close-out). An agent running from the installed program folder, or a version folder an update
/// made beneath it, registers in this user's own keys and the agent's native-messaging folder: the updater's own test (see
/// <see cref="Installation.IsWithin"/>). A development build whose two hooks name a scratch key beneath HKCU\Software\ToesigTests and a folder
/// registers there instead, wherever it runs from. Anything else (a test, a development build, a package run from where it was unpacked)
/// registers nothing, so none of them ever writes the user's real keys.
/// </summary>
/// <param name="Subkey">The key beneath the user's own hive under which the browsers' keys are written: empty for the hive itself.</param>
/// <param name="Folder">The folder the manifests are written in.</param>
[SupportedOSPlatform("windows")]
public sealed record NativeMessagingPlace(string Subkey, string Folder)
{
    /// <summary>The key a development hook's scratch key must be beneath, relative to the user's own hive.</summary>
    public const string ScratchKeys = @"Software\ToesigTests";

    /// <summary>Whether this is the scratch key and folder a development build's hooks name, rather than the user's own.</summary>
    public bool Scratch => Subkey.Length > 0;

    /// <summary>
    /// The place for an agent running from <paramref name="runningFrom"/>, given this user's program folder <paramref name="programs"/> and
    /// data folder <paramref name="data"/> (null where none can be named), and the development hooks' scratch key and folder (null in a
    /// release build, which reads none); null where nothing may be written.
    /// </summary>
    public static NativeMessagingPlace? For(string runningFrom, string? programs, string? data, string? scratchKey, string? scratchFolder)
    {
        ArgumentNullException.ThrowIfNull(runningFrom);

        // Both hooks or neither, the key beneath the scratch keys and the folder a full path; hooks that name anything else name nothing,
        // and the rule goes on as if they were not set.
        if (scratchKey is not null && IsScratchKey(scratchKey) && scratchFolder is not null && Path.IsPathFullyQualified(scratchFolder))
        {
            return new NativeMessagingPlace(scratchKey, scratchFolder);
        }

        return programs is not null && data is not null && Installation.IsWithin(runningFrom, programs)
            ? new NativeMessagingPlace("", Path.Combine(data, "native-messaging"))
            : null;
    }

    /// <summary>
    /// What the log says, once, at the start of an agent with no place (in the Mac's manner): why nothing is written, and in a development
    /// build the two hooks that would have it write (<paramref name="hooks"/>, null in a release build, whose binaries name no hook).
    /// </summary>
    public static string NothingWritten(string? hooks) =>
        "browsers: no browser is connected and nothing is written for one, because this agent is not running from the installed program folder"
        + (hooks is null ? "" : $" and {hooks} name no scratch key and folder");

    // A key beneath Software\ToesigTests, relative to the user's hive, each of its parts a name: never that key itself, never a key elsewhere.
    private static bool IsScratchKey(string key) =>
        key.StartsWith(ScratchKeys + @"\", StringComparison.OrdinalIgnoreCase) && key.Split('\\').All(part => !string.IsNullOrWhiteSpace(part));
}
