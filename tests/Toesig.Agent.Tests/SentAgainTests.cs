using System.Security.Cryptography;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Chat;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Policy;
using Toesig.Agent.Core.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// What a server says again on the connection it already has. After it has been deaf to its message bus it asks what each computer is still
/// owed and sends it (W49-S18): an admission with its policy, an exam's start and a waiting message. Each arrives twice here, and nothing
/// is done to the computer or shown to the child a second time. What is acknowledged again is meant to be.
/// </summary>
internal static class SentAgainTests
{
    public static void Run(Harness h)
    {
        h.Section("an admission, its policy, an exam's start and a message that arrive a second time on one connection change nothing and are shown once (W49-S18, development build)");
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-again-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            OverTheWire(h, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#else
        h.Skip("the relay inside the test is reached only by a development build");
#endif
    }

#if TOESIG_DEVELOPMENT
    private static void OverTheWire(Harness h, string folder)
    {
        Guid tenant = Guid.NewGuid(), membership = Guid.NewGuid(), exam = Guid.NewGuid();
        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", tenant.ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));

        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"));
        var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted" };
        var indicator = new CountingIndicator();
        var toExtension = new PolicyTests.Recorded();
        var screen = new PolicyTests.MadeUpScreen();
        screen.Apps.AddRange([new ClosableApp(10, 1, "Steam"), new ClosableApp(20, 1, "Chess")]);
        screen.Stubborn.Add(20);
        var told = new PolicyTests.ShownNotices();
        var clock = new TestClock();
        using var policy = new PolicyController(toExtension.Send, screen, clock, _ => { }, theme: null, tell: told.Show);
        var surface = new ChatTests.RecordingChat();
        var chat = new ChatController(surface);
        var asked = new ExamTests.Fakes();
        var controller = new ExamController(asked.Notice, asked.Camera, asked.Mic, asked.Ask, () => (PrivacyState.Allowed, PrivacyState.Allowed), () => "Ridge High");
        DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
        using var session = new AgentSession(connection, where.Tenant, indicator, sink => new CaptureService(new LiveVideoTests.NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { }, chat: chat, time: clock, policy: policy, exam: controller);
        using var stop = new CancellationTokenSource();
        Task<RelayResult> running = connection.RunAsync(stop.Token);
        try
        {
            var inbox = new PolicyTests.Inbox(relay);
            h.Expect(inbox.Find("hello") is not null && Eventually.Reaches(() => connection.Connected ? 1 : 0, 1), "connected");

            string[] owed =
            [
                $$"""{"type":"policyBundle","tenantId":"{{tenant:D}}","deviceId":"11223344-5566-4778-899a-bbccddeeff00","protocolVersion":"1","membershipId":"{{membership:D}}","roomName":"Grade 9 Mathematics","webMode":"BLOCKLIST","blockedDomains":["games.example.org"],"allowedDomains":[],"notifyDomains":[],"blockedApps":["Steam","Chess"],"titleDetail":"APP_AND_DOMAIN"}""",
                $$"""{"type":"admit","membershipId":"{{membership:D}}","roomId":"room-1","roomName":"Grade 9 Mathematics","roomType":"ASSESSMENT","admittedAt":"2026-12-03T05:00:00.000Z","profile":{"captureScope":"FULL_DESKTOP","windowTitleDetail":"APP_AND_DOMAIN","recordingEligible":false},"effects":["INDICATOR_SHOW","POLICY_APPLY","CAPTURE_START"]}""",
                $$"""{"type":"examStart","examSessionId":"{{exam:D}}","membershipId":"{{membership:D}}","startedAt":"2026-12-04T05:00:00.000Z","windowEndsAt":"2026-12-04T06:00:00.000Z","effects":["CAMERA_INDICATOR_SHOW","CAMERA_START"],"scanRequired":false,"grantAlreadyGiven":false}""",
                $$"""{"type":"chatMessage","tenantId":"{{tenant:D}}","deviceId":"00000000-0000-0000-0000-000000000000","membershipId":"{{membership:D}}","protocolVersion":"{{Toesig.Agent.Core.ProtocolVersion.Current}}","messageId":"c1","scope":"DIRECT","fromName":"Ms Dube","body":"Open page 4","sentAt":"2026-12-03T05:00:00.000Z"}""",
            ];

            foreach (string message in owed)
            {
                relay.Send(message);
            }

            h.Expect(inbox.Find("admitAck") is not null && inbox.Find("examStartAck") is not null && inbox.Find("chatDelivered") is not null, "the first time: the admission, the exam's start and the message are each acknowledged");
            _ = Eventually.Reaches(() => policy.Passes, 1);
            Pass(clock, policy, 2);

            int asks = asked.Events.Count(e => e == "asked");
            int cameras = asked.Events.Count(e => e.StartsWith("camera", StringComparison.Ordinal));
            string[] banners = indicator.Said();
            int closes = screen.Asked.Count;
            int notices = told.Tried;
            // Taken off what has arrived, so that what arrives after the second time is told apart from it.
            int reported = 0;
            while (inbox.Find("activityEvent", TimeSpan.FromSeconds(1.5)) is not null)
            {
                reported++;
            }

            h.Expect(asks == 1 && banners.Length == 1 && surface.Last is { Count: 1 } && notices >= 1 && closes >= 1 && reported >= 1, $"asked once, one banner, one message, and what was closed told to the child and reported ({asks}, {banners.Length}, {surface.Last?.Count}, {notices}, {closes}, {reported})");

            foreach (string message in owed)
            {
                relay.Send(message);
            }

            h.Expect(inbox.Find("admitAck") is not null && inbox.Find("chatDelivered") is not null && inbox.Find("examStartAck") is not null, "the second time each is acknowledged again, which is how the server learns that it arrived");
            Pass(clock, policy, 3);
            string? closedAgain = inbox.Find("activityEvent", TimeSpan.FromSeconds(1.5));

            h.Expect(asked.Events.Count(e => e == "asked") == asks, "the child is not asked about the camera again");
            h.Expect(asked.Events.Count(e => e.StartsWith("camera", StringComparison.Ordinal)) == cameras && asked.Camera.IsOn && asked.Notice.IsShowing && !asked.Events.Contains("notice cleared"), "the camera is not opened or closed again, and its notice stays");
            h.Expect(indicator.Said().SequenceEqual(banners) && indicator.IsShowing && indicator.Cleared == 0, "the banner says what it said, once");
            h.Expect(surface.Last is { Count: 1 } && surface.Last[0].Body == "Open page 4" && chat.UnreadCount == 0, "the message is in the conversation once");
            h.Expect(screen.Asked.Count == closes && told.Tried == notices, "nothing is asked to close again and the child is not told again");
            h.Expect(closedAgain is null, "and nothing is reported closed again");
        }
        finally
        {
            stop.Cancel();
            _ = running.Wait(TimeSpan.FromSeconds(10));
        }
    }

    // The policy's next passes, one renewal apart, so that anything a second bundle had armed would have happened.
    private static void Pass(TestClock clock, PolicyController policy, int passes)
    {
        for (int i = 0; i < passes; i++)
        {
            int before = policy.Passes;
            clock.Advance(PolicyController.Renewal);
            _ = Eventually.Reaches(() => policy.Passes, before + 1);
        }
    }

    // The banner as the child sees it: what it says, each time that changes, and how often it was taken down.
    private sealed class CountingIndicator : IIndicatorSurface
    {
        private readonly Lock _gate = new();
        private readonly List<string> _said = [];

        public bool IsShowing { get; private set; }

        public int Cleared { get; private set; }

        public void Show(IndicatorContent content)
        {
            lock (_gate)
            {
                string line = content.ToString()!;
                if (_said.Count == 0 || _said[^1] != line)
                {
                    _said.Add(line);
                }

                IsShowing = true;
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                Cleared++;
                IsShowing = false;
            }
        }

        public string[] Said()
        {
            lock (_gate)
            {
                return [.. _said];
            }
        }
    }
#endif
}
