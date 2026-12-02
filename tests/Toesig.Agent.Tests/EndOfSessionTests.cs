using System.Diagnostics;
using Toesig.Agent.Core.RunModel;

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W35-S4-AC9) Windows' end-of-session notice (ADR-0072 item 6), heard in this process: a hidden top-level window answers
/// Windows' question at once and never refuses it; a notice Windows confirms ends the program cleanly, says so, and holds Windows back
/// until the program has finished, never longer than its hold; one Windows does not confirm, which any program running as the
/// student could send, is logged and ignored; one that says the session is not ending after all changes nothing; a close, destroy
/// or quit message from outside leaves the window hearing; a window that cannot be made is logged, not thrown; and a failure while
/// hearing the notice is never thrown back into Windows. The programs themselves, hearing planted notices, are in
/// <see cref="RunModelTests"/>.
/// </summary>
internal static class EndOfSessionTests
{
    // How a program's log says a notice was believed, and how it says one was not: neither phrase is part of the other.
    private const string Believed = "(Windows' notice, confirmed)";
    private const string Ignored = "so it is ignored";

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

        void Forget()
        {
            lock (said)
            {
                said.Clear();
            }
        }

        static string Name() => "test-" + Guid.NewGuid().ToString("N");

        using (var confirmed = new EndOfSession(Name(), Log, () => true))
        {
            h.Expect(confirmed.Listening, "a window is made to hear Windows' end-of-session notice");
            h.Expect(WindowMessages.TopLevelAndHidden(confirmed.Window), "a top-level window, never shown, so it hears what Windows sends only to top-level windows");
            h.Equal(WindowMessages.Send(confirmed.Window, EndOfSession.QueryEndSession, 0, EndOfSession.LogOff, 5_000), (nint?)1, "Windows' question whether the session may end is answered at once, and never refused");

            // Sent from another thread, as Windows sends it: the answer is held back until the program has finished.
            Task<nint?> answered = Task.Run(() => WindowMessages.Send(confirmed.Window, EndOfSession.EndSession, 1, EndOfSession.LogOff, 10_000));
            h.Expect(confirmed.Ending.WaitHandle.WaitOne(5_000), "a notice Windows confirms ends the program cleanly");
            h.Expect(Said(Believed), "and the program says so in its log");
            h.Expect(!answered.Wait(500), "Windows is held back after it, until the program has finished");
            var clock = Stopwatch.StartNew();
            confirmed.Dispose();
            h.Expect(answered.Wait(5_000) && clock.Elapsed < TimeSpan.FromSeconds(4), "and let go as soon as it has, the window closed and its thread ended at once, not after the five seconds it would wait for a thread that never ends");
            h.Expect(WindowMessages.Find(confirmed.ClassName) == 0, "leaving no window behind");
        }

        using (var bounded = new EndOfSession(Name(), Log, () => true, TimeSpan.FromMilliseconds(300)))
        {
            var clock = Stopwatch.StartNew();
            h.Expect(WindowMessages.Send(bounded.Window, EndOfSession.EndSession, 1, EndOfSession.LogOff, 10_000) is not null && clock.Elapsed < TimeSpan.FromSeconds(3), "and never held back longer than the hold allows, finished or not");
        }

        Forget();
        using (var forged = new EndOfSession(Name(), Log, () => false))
        {
            h.Expect(forged.Listening && WindowMessages.Send(forged.Window, EndOfSession.EndSession, 1, EndOfSession.LogOff, 5_000) is not null && !forged.Ending.IsCancellationRequested, "a notice Windows does not confirm, which any program could send, is ignored");
            h.Expect(Said(Ignored) && !Said(Believed), "and logged as ignored");
            for (int forgery = 0; forgery < 50; forgery++)
            {
                _ = WindowMessages.Send(forged.Window, EndOfSession.EndSession, 1, EndOfSession.LogOff, 5_000);
            }

            int lines;
            lock (said)
            {
                lines = said.Count(line => line.Contains(Ignored, StringComparison.Ordinal));
            }

            h.Equal(lines, 1, "once, however many come, then at most once a minute, so a flood of forged notices cannot push the log's history out");
        }

        h.Expect(Said("50 more notices that the session is ending, which Windows did not confirm, were ignored"), "and the ones not yet counted are counted when the window closes, so a flood that ends is still in the log");

        using (var afterAll = new EndOfSession(Name(), Log, () => true))
        {
            h.Expect(afterAll.Listening && WindowMessages.Send(afterAll.Window, EndOfSession.EndSession, 0, 0, 5_000) is not null && !afterAll.Ending.IsCancellationRequested, "a notice that the session is not ending after all changes nothing");
        }

        h.Section("nothing from outside takes the window away, and nothing in it is thrown back into Windows");

        Forget();
        using (var survivor = new EndOfSession(Name(), Log, () => true))
        {
            WindowMessages.Post(survivor.Window, WindowMessages.Close, 0, 0);
            _ = WindowMessages.Send(survivor.Window, WindowMessages.Destroy, 0, 0, 5_000);
            WindowMessages.Post(survivor.Window, WindowMessages.Quit, 0, 0);
            Thread.Sleep(300);
            h.Expect(WindowMessages.TopLevelAndHidden(survivor.Window) && WindowMessages.Send(survivor.Window, EndOfSession.QueryEndSession, 0, EndOfSession.LogOff, 5_000) == 1 && !Said("stopped hearing"), "a close, destroy or quit message from outside leaves the window there and hearing, so no other program can take it away");
        }

        string twice = Name();
        using (var first = new EndOfSession(twice, Log, () => true))
        using (var second = new EndOfSession(twice, Log, () => true))
        {
            h.Expect(first.Listening && !second.Listening && Said("cannot be heard here (Windows error 1410)"), "a window that cannot be made (here, its class already taken) is logged, never thrown, and the program carries on");
        }

        using (var throwing = new EndOfSession(Name(), Log, () => throw new InvalidOperationException("planted")))
        {
            h.Expect(WindowMessages.Send(throwing.Window, EndOfSession.EndSession, 1, EndOfSession.LogOff, 5_000) is not null && !throwing.Ending.IsCancellationRequested && Said("hearing the end-of-session notice failed: InvalidOperationException"), "a failure while hearing the notice is logged, never thrown back into Windows, which would end the program");
        }

        h.Expect(!EndOfSession.SessionIsEnding(), "and Windows says this session, which is running these tests, is not ending");
    }
}
