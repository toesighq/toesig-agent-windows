using Toesig.Agent.Core.RunModel;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC9) Windows' end-of-session notice (ADR-0072 item 6), heard in this process: a hidden top-level window answers
/// Windows' question at once and never refuses it; a notice Windows confirms ends the program cleanly and says so; one Windows does
/// not confirm, which any program running as the student could send, is logged and ignored; and one that says the session is not
/// ending after all changes nothing. The programs themselves, hearing planted notices, are in <see cref="RunModelTests"/>.
/// </summary>
internal static class EndOfSessionTests
{
    public static void Run(Harness h)
    {
        h.Section("a hidden top-level window hears the notice, and only a notice Windows confirms ends the program");

        var said = new List<string>();
        void Log(string line)
        {
            lock (said)
            {
                said.Add(line);
            }
        }

        bool Said(string part)
        {
            lock (said)
            {
                return said.Any(line => line.Contains(part, StringComparison.Ordinal));
            }
        }

        using (var confirmed = new EndOfSession("test-" + Guid.NewGuid().ToString("N"), Log, () => true))
        {
            h.Expect(confirmed.Listening, "a window is made to hear Windows' end-of-session notice");
            h.Expect(WindowMessages.TopLevelAndHidden(confirmed.Window), "a top-level window, never shown, so it hears what Windows sends only to top-level windows");
            h.Equal(WindowMessages.Send(confirmed.Window, EndOfSession.QueryEndSession, 0, EndOfSession.LogOff, 5_000), (nint?)1, "Windows' question whether the session may end is answered at once, and never refused");
            WindowMessages.Post(confirmed.Window, EndOfSession.EndSession, 1, EndOfSession.LogOff);
            h.Expect(confirmed.Ending.WaitHandle.WaitOne(5_000), "a notice Windows confirms ends the program cleanly");
            h.Expect(Said("the session is ending"), "and the program says so in its log");
        }

        using (var forged = new EndOfSession("test-" + Guid.NewGuid().ToString("N"), Log, () => false))
        {
            h.Expect(forged.Listening && WindowMessages.Send(forged.Window, EndOfSession.EndSession, 1, EndOfSession.LogOff, 5_000) is not null && !forged.Ending.IsCancellationRequested, "a notice Windows does not confirm, which any program could send, is ignored");
            h.Expect(Said("ignored"), "and logged");
        }

        using (var afterAll = new EndOfSession("test-" + Guid.NewGuid().ToString("N"), Log, () => true))
        {
            h.Expect(afterAll.Listening && WindowMessages.Send(afterAll.Window, EndOfSession.EndSession, 0, 0, 5_000) is not null && !afterAll.Ending.IsCancellationRequested, "a notice that the session is not ending after all changes nothing");
        }

        h.Expect(!EndOfSession.SessionIsEnding(), "and Windows says this session, which is running these tests, is not ending");
    }
}
