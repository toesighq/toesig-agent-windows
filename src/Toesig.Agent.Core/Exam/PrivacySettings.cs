using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Toesig.Agent.Core.Exam;

/// <summary>What Windows' own privacy settings allow a desktop program for the camera or the microphone.</summary>
public enum PrivacyState
{
    /// <summary>Nothing in Windows' settings refuses it.</summary>
    Allowed,

    /// <summary>The user has turned off apps' access to it.</summary>
    BlockedForApps,

    /// <summary>The user has turned off desktop apps' access to it, which is the switch that governs this agent.</summary>
    BlockedForDesktopApps,

    /// <summary>Access is turned off for the whole computer.</summary>
    BlockedForDevice,

    /// <summary>A policy set by an administrator refuses it.</summary>
    BlockedByPolicy,
}

/// <summary>
/// Windows' own camera and microphone privacy settings (W35-S11-AC3), read and reported as their own state, never changed or worked
/// around: the user's switch for apps and for desktop apps, the computer's, and an administrator's policy. A setting not written is taken
/// as allowed, as Windows takes it. The keys are given, so the tests read keys of their own and never the computer's real ones.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PrivacySettings(RegistryKey user, RegistryKey machine)
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
    private const string Policy = @"Software\Policies\Microsoft\Windows\AppPrivacy";

    /// <summary>This Windows user's and this computer's settings.</summary>
    public static PrivacySettings ForThisUser() => new(Registry.CurrentUser, RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64));

    /// <summary>What the settings allow for the camera.</summary>
    public PrivacyState Camera() => Read("webcam", "LetAppsAccessCamera");

    /// <summary>What the settings allow for the microphone.</summary>
    public PrivacyState Microphone() => Read("microphone", "LetAppsAccessMicrophone");

    /// <summary>What the student and the family are told for a state; null when it is allowed.</summary>
    public static string? Explained(PrivacyState state, string device) => state switch
    {
        PrivacyState.BlockedForApps => $"Windows' privacy settings do not let apps use the {device}. It can be turned on in Settings, under Privacy, {Capitalised(device)}.",
        PrivacyState.BlockedForDesktopApps => $"Windows' privacy settings do not let desktop apps use the {device}. It can be turned on in Settings, under Privacy, {Capitalised(device)}, \"Let desktop apps access your {device}\".",
        PrivacyState.BlockedForDevice => $"The {device} is turned off for everyone on this computer in Windows' privacy settings. Whoever looks after the computer can turn it on.",
        PrivacyState.BlockedByPolicy => $"A setting chosen by whoever manages this computer does not let apps use the {device}.",
        _ => null,
    };

    private static string Capitalised(string device) => device.Length == 0 ? device : char.ToUpperInvariant(device[0]) + device[1..];

    private PrivacyState Read(string capability, string policy)
    {
        try
        {
            using (RegistryKey? policies = machine.OpenSubKey(Policy))
            {
                // Written as a number or as text, an administrator's "force deny" (2) is read either way.
                if (policies?.GetValue(policy) is { } forced && (forced is int number ? number == 2 : forced is long wide ? wide == 2 : string.Equals(forced.ToString(), "2", StringComparison.Ordinal)))
                {
                    return PrivacyState.BlockedByPolicy;
                }
            }

            if (Denied(machine, Store + capability))
            {
                return PrivacyState.BlockedForDevice;
            }

            if (Denied(user, Store + capability))
            {
                return PrivacyState.BlockedForApps;
            }

            return Denied(user, Store + capability + @"\NonPackaged") ? PrivacyState.BlockedForDesktopApps : PrivacyState.Allowed;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // A setting the agent may not read is not taken as a refusal: the device's own opening says whether it is allowed.
            return PrivacyState.Allowed;
        }
    }

    private static bool Denied(RegistryKey root, string path)
    {
        using RegistryKey? key = root.OpenSubKey(path);
        return key?.GetValue("Value") is string value && string.Equals(value, "Deny", StringComparison.OrdinalIgnoreCase);
    }
}
