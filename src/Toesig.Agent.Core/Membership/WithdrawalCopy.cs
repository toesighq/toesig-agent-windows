namespace Toesig.Agent.Core.Membership;

/// <summary>
/// What a consent withdrawal shows the household on Windows (W12-S7-AC3, W35-S22-AC1). The headline and the body are the server's, shown as
/// it wrote them: the agent does not explain a decision a parent made and it did not witness (the protocol's WithdrawDirective). The steps
/// for removing Toesig are this agent's own, since the server's name the Mac's Finder and Bin, which a Windows computer does not have. Toesig
/// never removes itself: software on a family's computer is theirs to remove (ADR-0022).
/// </summary>
public static class WithdrawalCopy
{
    /// <summary>The protocol's own headline, shown only when the server's has nothing left once cleaned.</summary>
    public const string Headline = "Supervision has stopped on this computer";

    /// <summary>
    /// The step for the extension in a browser, which the uninstall leaves: D183's words, the protocol's own Windows step, naming any browser
    /// (W50-S9-AC2). Until W50 it named Microsoft Edge and Google Chrome alone, two of the eight browsers Toesig can be added to since W48
    /// (ADR-0108), and Firefox calls its page Add-ons.
    /// </summary>
    public const string BrowserStep = "If Toesig was added to a browser, open that browser's Extensions or Add-ons page and choose Remove beside Toesig.";

    /// <summary>
    /// How to remove Toesig from a Windows computer, in place of the server's steps for a Mac. The uninstall removes the program, its data, its
    /// startup entry and the browsers' link to it; the extension itself stays in each browser it was added to until it is removed there, so
    /// how to remove it there is said last (the reviews of W35's fifty-first milestone: "nothing else needs uninstalling" was not true).
    /// </summary>
    public const string HowToRemove =
        "You can now remove Toesig from this computer: open Settings, go to Apps, find Toesig in the list of installed apps and choose Uninstall. " + BrowserStep;

    /// <summary>
    /// Said only when the agent could not remove its own startup entry (ADR-0022's self-disable failed): the server's body says Toesig will not
    /// start again, and on this computer that is not so until it is removed. It still cannot watch the screen: the school cannot admit a student
    /// whose consent is withdrawn (the server's admission check, W12-S7-AC4).
    /// </summary>
    public const string NotSwitchedOff =
        "Toesig could not stop itself starting when this computer's user signs in, so it will start again until it is removed as described here. It will not watch the screen: the school cannot supervise this computer while consent is withdrawn.";

    /// <summary>The notice's one button.</summary>
    public const string Close = "Close";

    /// <summary>Every sentence of the agent's own on the notice, for the checks that hold what a family reads to the honesty pattern.</summary>
    public static IReadOnlyList<string> All { get; } = [Headline, HowToRemove, NotSwitchedOff, Close];

    /// <summary>
    /// The server's paragraphs as the household reads them, with <see cref="NotSwitchedOff"/> after them only when this copy's startup entry
    /// is there and could not be removed: the one outcome in which the server's "will not start again" is not so on this computer.
    /// </summary>
    public static IReadOnlyList<string> ForHousehold(IReadOnlyList<string> body, Setup.SelfDisable disabled)
    {
        ArgumentNullException.ThrowIfNull(body);
        return disabled == Setup.SelfDisable.NotRemoved ? [.. body, NotSwitchedOff] : body;
    }

    /// <summary>
    /// The server's headline as the notice may show it, one plain line with no control or invisible character, or the protocol's own when
    /// nothing is left; and the server's body as the notice may show it, its paragraphs kept, or nothing at all when nothing is left.
    /// </summary>
    public static (string Headline, IReadOnlyList<string> Body) FromServer(string? headline, string? body)
    {
        string shown = Surfaces.IndicatorContent.Clean(headline) ?? Headline;
        IReadOnlyList<string> paragraphs = body is null
            ? []
            : [.. Chat.StudentChatCopy.CleanBody(body).Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0)];
        return (shown, paragraphs);
    }
}
