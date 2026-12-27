using System.Runtime.Versioning;
#if TOESIG_DEVELOPMENT
using Toesig.Agent.Core.RunModel;
#endif

namespace Toesig.Agent.Core.Exam.Windows;

/// <summary>
/// The microphone the agent's exam mode is given (W57, D298): the computer's own. A development build lists none and opens none, whatever is
/// plugged in, unless a test tells it to: the program's own tone in its place, or the computer's own. A release build has no such choice.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ThisComputersMicrophone
{
    /// <summary>How many microphones there are, opening none; null, with why, when they cannot be listed.</summary>
    public static int? Count(out string? why)
    {
#if TOESIG_DEVELOPMENT
        switch (DevelopmentHooks.Microphone)
        {
            case "real":
                break;
            case "tone":
                why = null;
                return 1;
            default:
                why = null;
                return 0;
        }
#endif
        return WasapiMicrophone.Count(out why);
    }

    /// <summary>The microphone, not yet opened.</summary>
    public static IMicrophoneSource Make() =>
#if TOESIG_DEVELOPMENT
        DevelopmentHooks.Microphone switch
        {
            "real" => new WasapiMicrophone(),
            "tone" => new ToneMicrophone(TimeProvider.System),
            _ => throw new MicrophoneFailedException(MicrophoneCopy.Gone),
        };
#else
        new WasapiMicrophone();
#endif
}
