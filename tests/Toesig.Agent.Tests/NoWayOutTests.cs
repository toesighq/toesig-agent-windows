using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Chat;
using Toesig.Agent.Core.Extension;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S22-AC10) Nothing on the student's computer withdraws from supervision (W12-S7-AC2, ADR-0022): withdrawal is the parent's,
/// through the school, never a button on the device in the student's hands, and the only way off the computer is the family's uninstall
/// from Windows' Settings. Every control the student can reach is listed here, in the notification area's menu, the chat panel and the
/// banner, with every kind of message the browser extension can send, and none stops, pauses or releases anything; a control or a kind
/// added later is seen here, since each list must be exactly the one written down.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class NoWayOutTests
{
    private static readonly ThemeTokens _school = new("Ridge High", "#1a4d8f", "#ffffff", false, 1, null, null);

    // Words a control that took the student out of supervision would carry.
    private static readonly Regex _wayOut = new(@"\b(quit|exit|stop|pause|withdraw|disable|turn off|switch off|leave|uninstall|log out|sign out|release me|end)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static void Run(Harness h)
    {
        h.Section("nothing on the student's computer withdraws from supervision: every control and every message the extension can send is listed, and none does (W35-S22-AC10, as W12-S7-AC2)");

        using var ui = new InterfaceThread();
        var room = new Admission(Guid.NewGuid(), CaptureScope.FullDesktop, "Grade 9 Mathematics", "Ms Dube");
        using (var icon = new WindowsStatusIcon(ui, () => new PanelSituation(true, room, null, true, "Ms Dube"), () => _school, () => 1, () => { }))
        {
            string[] menu = [.. icon.MenuItems().Where(item => !item.Separator).Select(item => $"{item.Name} {item.Text}")];
            string[] offending = [.. menu.Where(item => _wayOut.IsMatch(item))];
            h.Expect(menu.Length > 0 && offending.Length == 0, offending.Length == 0 ? $"the notification area's menu, in a room with a message waiting, offers no way out ({menu.Length} items)" : "the menu offers a way out: " + string.Join(" | ", offending));
        }

        using (var panel = new WindowsChatPanel(ui, _ => true))
        {
            var chat = new ChatController(panel) { SchoolName = () => "Ridge High" };
            chat.Received("m1", "Ms Dube", "Open page 4", toWholeRoom: false);
            string[] controls = [.. panel.Controls().Select(control => control.Name)];
            string[] known = [StudentChatCopy.ReplyLabel, StudentChatCopy.SendButton, StudentChatCopy.AwayButton, StudentChatCopy.FinishButton, StudentChatCopy.CloseButton];
            string[] unknown = [.. controls.Where(name => !known.Contains(name))];
            h.Expect(controls.Length == known.Length && unknown.Length == 0, unknown.Length == 0 && controls.Length == known.Length ? "the chat panel's controls are exactly its field, Send, stepping away, finishing and Close: closing it hides the conversation and nothing else" : $"the chat panel has controls this test does not know: {string.Join(" | ", controls)}");
            h.Expect(!controls.Any(name => _wayOut.IsMatch(name)), "and none of them reads as a way out");
        }

        using (var indicator = new WindowsIndicator(ui))
        {
            indicator.Show(new IndicatorContent("Ridge High", "#1a4d8f", "#ffffff", false, null, "Grade 9 Mathematics", "Ms Dube is watching"));
            (string name, _, _) = indicator.SizeControl();
            h.Expect(name.Length > 0 && !_wayOut.IsMatch(name), $"the banner's one control makes it smaller or larger, and never closes it ({name})");
            indicator.Clear();
        }

        Type[] kinds = [.. typeof(ExtensionInbound).Assembly.GetTypes().Where(type => type.IsSubclassOf(typeof(ExtensionInbound)) && !type.IsAbstract)];
        string[] names = [.. kinds.Select(type => type.Name).Order(StringComparer.Ordinal)];
        h.Expect(names.SequenceEqual(["ExtensionActivity", "ExtensionEgress", "ExtensionHello", "ExtensionMatches", "ExtensionRefused", "ExtensionTabs"]), $"the browser extension can send six kinds of message, each a report or a hello, none a command: {string.Join(", ", names)}");
        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }
}
