namespace Toesig.Agent.Core.Setup;

/// <summary>
/// What tells the parent that a launch of setup cannot go on (W22-S5-AC3, W24-S7-AC4, W35-S22-AC6): a window in plain words, never only
/// a line in a log nobody reads, as the Mac's LaunchNotice does. Until W35-S22, setup already open and setup with no usable configuration
/// each ended with a log line alone and nothing on the screen.
/// </summary>
public interface ILaunchNotice
{
    /// <summary>Shows the parent a window with the title and the message, and returns once they have closed it.</summary>
    void Show(string title, string message);

    /// <summary>Says it in words and in the log together: the log carries the technical reason and the window none of it.</summary>
    void Say(string title, string message, string technical, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(log);
        log($"{title}: {technical}");
        Show(title, message);
    }
}

/// <summary>What a launch of setup that cannot go on says to the parent, in the Mac's words where the Mac has them (LaunchExplanation).</summary>
public static class SetupLaunchCopy
{
    public const string AlreadyOpenTitle = "Toesig's setup is already open";

    /// <summary>Setup is open in this session already (the Mac's app has one window and no such case).</summary>
    public const string AlreadyOpen = "Setup is already open on this computer. Look for its window, which may be behind another one.";

    /// <summary>The Mac's title for setup started without what it needs.</summary>
    public const string CannotStartTitle = "Toesig could not start setting up";

    /// <summary>The Mac's words for setup started without what it needs.</summary>
    public const string CannotStart = "Toesig was opened without the details it needs to set itself up. Please use the setup link your school sent you. If that does not work, ask your school to send it again.";

    /// <summary>Every sentence a parent can read from a launch that cannot go on, for the checks that hold it to the honesty pattern.</summary>
    public static IReadOnlyList<string> All { get; } = [AlreadyOpenTitle, AlreadyOpen, CannotStartTitle, CannotStart];
}
