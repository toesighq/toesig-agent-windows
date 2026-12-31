using System.Reflection;
using System.Runtime.Versioning;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Capture.Windows;
using Toesig.Agent.Core.Chat;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Diagnostics;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Exam.Windows;
using Toesig.Agent.Core.Extension;
using Toesig.Agent.Core.Findings;
using Toesig.Agent.Core.Inventory;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Policy;
using Toesig.Agent.Core.RunModel;
using Toesig.Agent.Core.Setup;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Core.Transport;
using Toesig.Agent.Core.Video;
using Toesig.Agent.Core.Video.Windows;
using Toesig.Agent.Surfaces;

// The agent (ADR-0072): one per user session, held by its session-local lock. Another agent already holding it, or something that is
// not a lock holding its name, means this one exits with a code of its own, which the supervisor answers by trying again in a minute.
// A crash is logged and ends the process at once. It reads its launch configuration, runs its link to the relay and waits for the
// session to end, which Windows' notice, confirmed, says (ADR-0072 items 4 and 6); a development build's test hooks can make it stop with a
// chosen code, or crash.
[assembly: SupportedOSPlatform("windows")]

// The version, and nothing else (ADR-0085 decision 6): what the updater's health check runs a new build with. It opens no log, takes no
// lock and reaches nothing, so a build that cannot even say its version is never made current.
if (args is ["version"])
{
    string said = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    Console.Out.WriteLine(said.Split('+')[0]);
    return 0;
}

var log = new AgentLog(Path.Combine(DevelopmentHooks.LogDirectory ?? AgentLog.Folder, "agent.log"));
Crashes.Quietly(log, "the agent");

// Install and uninstall (W35-S16): their own modes, which take no session lock and start no link to the relay.
if (InstallMode.Asked(args))
{
    return InstallMode.Run(args, log, Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown");
}

#if TOESIG_DEVELOPMENT
// Setup's steps without its window, for the live runs against the dev stack: a development build's mode only (W35-S2-AC5).
if (DevelopmentEnrolment.Asked(args))
{
    return DevelopmentEnrolment.Run(args, log, Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown");
}
#endif

// Setup (W35-S8): its own mode, opened by the installer or the parent, which takes no session lock and starts no link to the relay.
if (SetupArguments.Asked(args))
{
    return SetupMode.Run(args, log, Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown");
}

LockAttempt attempt = SessionLock.Take(SessionLocks.Agent + DevelopmentHooks.LockSuffix);
if (attempt.Lock is not { } mutex)
{
    log.Write(attempt.State == LockState.Held
        ? "another agent holds this session's lock, so this one stops for the supervisor to try again later"
        : $"this session's lock could not be opened ({attempt.Why}): something else in the session holds its name, so this one stops for the supervisor to try again later");
    return ExitCodes.LockHeld;
}

// The window outlives the lock. On a believed notice it holds Windows back until the agent has ended itself below, so it is never
// disposed on that path; the using is for the early returns (a planted code in a development build).
using var endOfSession = new EndOfSession("agent", log.Write);
using (mutex)
{
    try
    {
        string version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        log.Started(version);
        if (DevelopmentHooks.CrashIn("agent"))
        {
            throw new InvalidOperationException("a crash planted by the run model's test");
        }

        if (DevelopmentHooks.NextExitCode() is { } planted)
        {
            DevelopmentHooks.WaitForRelease();
            log.Write($"stopping with the planted code {planted}");
            return planted;
        }

        // The link to the relay, the configuration read once here (ADR-0072 item 4): with none usable, the agent stops with the code the
        // supervisor answers by trying again in a minute.
        // What answers the relay is attached before the link starts: the indicator on its own interface thread (ADR-0083), the Windows
        // capture source (ADR-0082), and the session that applies admissions and releases and sends capture on the connection. The hello
        // reports the screen permission and the beat says locked while the screen is locked or capture is interrupted.
        using var surfaces = new AgentSurfaces(log.Write, LastAgent.ExitCode(args));
        using AgentRelay? relay = AgentRelay.Start(
            DevelopmentHooks.ConfigurationPath ?? LaunchConfigurationFile.DefaultPath,
            DevelopmentHooks.CredentialPath ?? CredentialStore.DefaultPath,
            version,
            log.Write,
            surfaces.Attach);
        if (relay is null)
        {
            return ExitCodes.NotConfigured;
        }

        // Only the end of the session ends this wait. An agent ended without the notice leaves its lock abandoned, and the next one takes
        // it over (RunModelTests). At the end the link is stopped first, its close sent, waiting at most a second.
        // A link that ends on its own, which nothing should ever cause, ends the agent with a crash's code, for the supervisor to start
        // it again in ten seconds rather than leave it waiting with no connection.
        int ended = WaitHandle.WaitAny([endOfSession.Ending.WaitHandle, ((IAsyncResult)relay.Running).AsyncWaitHandle, surfaces.UpdateReady.WaitHandle, surfaces.Withdrawn.WaitHandle]);
        if (ended == 2)
        {
            // An update made current outside a membership (ADR-0085 decision 8): the link closed, and the supervisor starts the new version at once.
            relay.Stop();
            return ExitCodes.Updated;
        }

        if (ended == 3)
        {
            // Consent was withdrawn (W35-S22-AC1): the link stopped at once, so nothing more is sent or heard; the agent has already
            // self-disabled, as ADR-0022 says (its startup entry removed before the notice was drawn, below in the surfaces); it waits for
            // the household to close the notice, or for the session to end, and then stops cleanly either way, which the supervisor never
            // answers with a restart. It does not remove itself: the notice says how.
            relay.Stop();
            log.Write("consent was withdrawn, so the link to the relay is stopped and the agent ends once the notice is closed");
            _ = WaitHandle.WaitAny([endOfSession.Ending.WaitHandle, ((IAsyncResult)surfaces.WithdrawalRead).AsyncWaitHandle]);
            return ExitCodes.Clean;
        }

        if (ended == 1)
        {
            log.Write($"the link to the relay ended without being stopped{(relay.Running.Exception?.InnerException is { } error ? $" ({error.GetType().Name})" : "")}, so the agent stops for the supervisor to start it again");
            return LinkEndedOnItsOwn;
        }

        relay.Stop();
    }
    finally
    {
        mutex.ReleaseMutex();
    }
}

// Ended here, the lock released, while Windows is still held back by the window, so before Windows can end it, and with the code that
// says why: the supervisor, which asks Windows before every start, starts nothing while the session ends and starts the agent again
// if it goes on.
DevelopmentHooks.SessionGoesOn();
Environment.Exit(ExitCodes.SessionEnded);
return ExitCodes.SessionEnded;

/// <summary>
/// What the agent puts on the student's screen and captures, attached to the relay connection before its link starts, and taken down when
/// the agent ends: capture first, then the indicator, then the interface thread. If any of it cannot be made (the interface thread
/// cannot start, say), the agent ends with a crash's code and the supervisor starts it again: an agent that could capture without being
/// able to show the indicator must not run.
/// </summary>
internal sealed class AgentSurfaces(Action<string> log, int? lastExit) : IDisposable
{
    private InterfaceThread? _ui;
    private WindowsIndicator? _indicator;
    private DesktopDuplicationSource? _source;
    private AgentSession? _session;
    private static readonly string[] _libraries = ["Toesig.Agent.dll", "Toesig.Agent.Core.dll", "Toesig.Agent.Surfaces.dll"];
    private WindowsStatusIcon? _status;
    private WindowsStudentNotice? _notices;
    private WindowsChatPanel? _chatPanel;
    private WindowsExamNotice? _examNotice;
    private Toesig.Agent.Core.Exam.ExamCamera? _examCamera;
    private Toesig.Agent.Core.Exam.ExamMicrophone? _examMicrophone;
    private WindowsExamQuestion? _examQuestion;
    private MicrophoneWatch? _microphoneWatch;
    private readonly CancellationTokenSource _themeStop = new();
    private HttpMessageInvoker? _themeHttp;
    private Task? _themeRunning;
    private ExtensionPipe? _extensionPipe;
    private readonly CancellationTokenSource _updatesStop = new();
    private Task? _updates;

    /// <summary>Set when an update has been made current and the agent should end for the supervisor to start it.</summary>
    public ManualResetEventSlim UpdateReady { get; } = new();

    /// <summary>Set when consent was withdrawn: the agent stops its link and ends once the household has closed the notice.</summary>
    public ManualResetEventSlim Withdrawn { get; } = new();

    /// <summary>The withdrawal's notice, complete once the household has closed it (or at once, if it could not be shown).</summary>
    public Task WithdrawalRead { get; private set; } = Task.CompletedTask;

    private WindowsWithdrawalNotice? _withdrawalNotice;
    private PolicyController? _policy;
    private BrowserGaps? _browserGaps;
    private System.Threading.Timer? _browserLook;

    // Windows' hardware H.264 encoder at the size and limits live video asks for (ADR-0089 decision 3), named in the agent's log.
    private static LiveVideoEncoders OpenEncoder(Action<string> log) => (width, height, fps, ceiling, pictures, failed) =>
    {
        MediaFoundationH264? encoder = MediaFoundationH264.Open(width, height, fps, ceiling, pictures, failed, out string? why);
        log(encoder is null ? $"live video's encoder did not open: {why}" : $"live video's encoder: {encoder.Name}, {width} by {height}");
        return (encoder, why);
    };

    // The same encoder for the recording (W59, ADR-0120), its pictures from the main display's own graphics card where that is asked and to be
    // had.
    private static RecordingEncoders OpenRecordingEncoder(DesktopDuplicationSource source, Action<string> log) => (width, height, fps, ceiling, onCard, pictures, failed) =>
    {
        string? noCard = null;
        using CardDevice? card = onCard ? source.OpenCard(out noCard) : null;
        if (onCard && card is null)
        {
            log($"recording: its pictures go through memory, since the graphics card will not have them: {noCard}");
            return (null, noCard);
        }

        MediaFoundationH264? encoder = MediaFoundationH264.Open(width, height, fps, ceiling, pictures, failed, out string? why, card);
        log(encoder is null ? $"recording: the encoder did not open: {why}" : $"recording: {encoder.Name}, {width} by {height}, {(encoder.OnCard ? "on the graphics card" : "through memory")}");
        return (encoder, why);
    };

    public void Attach(RelayConnection connection)
    {
        _ui = new InterfaceThread();
        _indicator = new WindowsIndicator(_ui);
        // The agent's own signature, its launcher's and its libraries', checked at start and said in every hello (W35-S13-AC3): a mismatch
        // is reported to the server and the agent keeps running.
        string folder = AppContext.BaseDirectory;
        string[] own = [.. new[] { Environment.ProcessPath ?? "" }.Concat(_libraries.Select(name => Path.Combine(folder, name))).Where(File.Exists)];
        string signature = SelfSignature.Check(own);
        connection.SignatureStatus = signature;
        if (signature == "mismatch")
        {
            log("the agent's own signature does not match its publisher's; the hello says so, and the agent keeps running");
        }

        var theme = new ThemeCache(DevelopmentHooks.DataFolder ?? ThemeCache.DefaultFolder, connection.Tenant);

        // The conversation with the teacher (W35-S9), its panel on the interface thread; cleared with the indicator at a release. In the
        // website's typefaces, registered the first time it draws, and the school's colours from the cache the indicator reads (ADR-0086).
        _chatPanel = new WindowsChatPanel(_ui, null, theme.Read, log);
        var chat = new ChatController(_chatPanel) { SchoolName = () => theme.Read()?.DisplayName ?? "Toesig" };
        _source = new DesktopDuplicationSource(new StudyBrowsers(log: log));
        var extensions = new ExtensionChannel();
        var inventory = new WindowsAppInventory();

        // The extension's pipe, made now so the room's policy can be given through it; it starts listening once the session is ready.
        _extensionPipe = new ExtensionPipe(ExtensionPipe.NameFor(PeerIdentity.Self) + DevelopmentHooks.LockSuffix, log);
        ExtensionPipe pipe = _extensionPipe;
        // The policy goes only to a connection a browser started whose extension has said hello, never to another program of the student's;
        // each one sent starts or continues a room's run of policies, which the channel's lease counts from (W50-S2-AC1).
        // What the block list did is told to the student in a notice of Toesig's own, as the Mac's, clear of the banner and beneath it
        // (W52-S15-AC2): never a Windows notification, which Windows holds back in front of a full-screen program and never shows where its
        // notifications are switched off. A notice not on the screen is tried again at the policy's next pass.
        _notices = new WindowsStudentNotice(_ui, _indicator, log);
        WindowsStudentNotice notices = _notices;
        _policy = new PolicyController(
            frame =>
            {
                if (ExtensionChannel.IsPolicy(frame))
                {
                    extensions.PolicySent();
                }

                return pipe.SendAsync(frame, extensions.Speaks);
            },
            new WindowsAppCloser(),
            TimeProvider.System,
            log,
            theme.Read,
            notices.Show);
        PolicyController policy = _policy;
        DesktopDuplicationSource source = _source;

        // Live video (W35-S12, ADR-0089): offered in the hello only once a hardware H.264 encoder has started on this computer, asked
        // now at a small size with no picture given to it; its frames come from the stills' own duplication of the main display.
        string data = DevelopmentHooks.DataFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Toesig");
        string version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        (int Width, int Height) checkAt = source.SizeFor(LiveVideoController.WidestPixels) ?? (1280, 720);
        string? noVideo = EncoderCheck.Run(
            () => MediaFoundationH264.Check(checkAt.Width, checkAt.Height),
            Path.Combine(data, "live-video-check"),
            version,
            ScreenLiveVideo.OpenPatience);
        log(noVideo is null ? "live video: a hardware H.264 encoder starts on this computer" : $"live video is not offered: {noVideo}");
        connection.LiveVideo = noVideo is null;

        // The last minutes of the screen, held for a flag (W59, ADR-0120): offered where the encoder starts. Where recording has crashed this
        // version on this computer it is still offered, and refused in words a teacher is told, never left unsaid.
        connection.ScreenRecording = noVideo is null;
        var recordingGuard = new RecordingGuard(Path.Combine(data, "screen-recording-running"), version, lastExit);
        if (recordingGuard.Never is { } never)
        {
            log($"recording: {never}");
        }

        // The sound of an exam's microphone (W57-S1, D293): whether this Windows can make it, asked now with silence of the program's own and
        // no microphone, under the same guards. The hello says it, and no child is asked about a microphone where it cannot.
        string? noSound = EncoderCheck.Run(MediaFoundationAac.Check, Path.Combine(data, "exam-sound-check"), version, ScreenLiveVideo.OpenPatience, "Windows' own sound encoder");
        log(noSound is null ? "a teacher can listen in an exam: this Windows makes the sound" : $"a teacher cannot listen in an exam on this computer: {noSound}");
        connection.ExamMicrophone = noSound is null;

        // The screen's lock, the agent's own reading of its session and of the desktop that takes the input (W50-S7, D156, D168): one
        // reader, given to capture, live video and the exam camera, so nothing of the screen or the camera is sent while it says locked,
        // whatever Desktop Duplication gives; and the beat says locked from capture, which holds it.
        var screenLock = new WindowsScreenLock(log);
        _session = new AgentSession(
            connection,
            connection.Tenant,
            _indicator,
            sink => new CaptureService(source, source.Displays, sink, connection.Tenant, () => connection.Device, TimeProvider.System, screenLock: screenLock),
            log,
            theme,
            chat,
            new EvasionScanner(new WindowsEvasionEnvironment()),
            inventory,
            TimeProvider.System,
            extensions,
            policy,
            Exam(theme, connection, log, screenLock, noSound, data),
            sink => new ScreenLiveVideo(source, OpenEncoder(log), sink, connection.Tenant, () => connection.Device, TimeProvider.System, noVideo, log, screenLock),
            around => new ScreenRecording(
                new ScreenRecorder(source, OpenRecordingEncoder(source, log), screenLock, recordingGuard, log, around.BannerShows),
                around with { ScreenLock = screenLock, MainDisplay = source.MainDisplay },
                TimeProvider.System,
                recordingGuard.Never));
        OpenExtensionChannel(extensions, _session, policy);
        StartUpdates(connection, _session);

        // The family's lines about browsers (W50-S4-AC1, W50-S3-AC3): every fifteen seconds, in a room and out of one, on this computer
        // only (D190); the log names browsers only in a room. Stopped with supervision: a consent withdrawal empties both lines at once.
        AgentSession looking = _session;
        _browserGaps = new BrowserGaps(
            () => [.. inventory.ProgramPaths().Select(path => BrowserIdentity.Of(path)).OfType<RunningBrowser>()],
            extensions.Attached,
            TimeProvider.System,
            log,
            () => looking.InMembership);
        BrowserGaps gaps = _browserGaps;
        _browserLook = new System.Threading.Timer(
            _ =>
            {
                try
                {
                    if (!gaps.Look())
                    {
                        _browserLook?.Change(Timeout.Infinite, Timeout.Infinite);
                    }
                }
#pragma warning disable CA1031 // A look that met anything is said and tried again at the next; it never ends the agent.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    log($"browsers: a look at the browsers could not be made ({error.GetType().Name})");
                }
            },
            null,
            BrowserGaps.Interval,
            BrowserGaps.Interval);

        // A consent withdrawal (W35-S22-AC1): the agent self-disables first, as ADR-0022 says, removing this copy's startup entry so it does
        // not start again at the next sign-in; then the household is told, in a notice that stays until they close it, which says so when
        // the entry could not be removed; and the agent stops, never started again by its supervisor (the program's wait, above).
        _withdrawalNotice = new WindowsWithdrawalNotice(_ui, theme.Read, log);
        WindowsWithdrawalNotice notice = _withdrawalNotice;
        // The steps always end with the agent let stop, whatever removing the entry or showing the notice throws (WithdrawalSteps).
        _session.Withdrawn += (headline, body) => WithdrawalSteps.Run(
            () =>
            {
                // Supervision stops: the browser check first, so the menu names no browser to a computer that is no longer supervised.
                gaps.Stop();
                return DisableThisCopy(log);
            },
            disabled => notice.ShowAsync(headline, WithdrawalCopy.ForHousehold(body, disabled)),
            shown => WithdrawalRead = shown,
            () => Withdrawn.Set(),
            log);

        // The school's branding, fetched at the start and hourly into the cache the indicator reads (W35-S6-AC3).
        _themeHttp = new HttpMessageInvoker(AgentConnections.Handler(connection.Where, log));
        var client = new ThemeClient(connection.Where, connection.Store, theme, _themeHttp, log);
        _themeRunning = Task.Run(() => client.RunAsync(TimeProvider.System, _themeStop.Token));
        AgentSession session = _session;
        string? said = null;
        connection.ScreenPermission = () =>
        {
            string permission = DesktopDuplicationSource.Permission(out string? reason);
            if (reason is not null && reason != said)
            {
                log($"the screen permission is reported denied: {reason}");
            }

            said = reason;
            return permission;
        };

        // The student's notification-area icon, from the start rather than from the first admission (W35-S6-AC4): the state read live
        // from the connection, the admission whose indicator is on the screen and the capture service, every time it is drawn.
        _status = new WindowsStatusIcon(
            _ui,
            () => session.Admitted is var admitted && admitted is not null
                ? new PanelSituation(connection.Connected, admitted, session.Capture.Gap, session.Capture.IsRunning, chat.Teacher, chat.Away, session.CameraMayBeOn, gaps.Missing, gaps.PrivateWindowsOff, session.MayListen, session.MicrophoneIsOpen, session.ExamIsRunning, session.SaysLiveVideo)
                : new PanelSituation(connection.Connected, null, null, session.Capture.IsRunning, CameraOn: session.CameraMayBeOn, WithoutToesig: gaps.Missing, PrivateWindowsOff: gaps.PrivateWindowsOff, MayListen: session.MayListen, MicrophoneOn: session.MicrophoneIsOpen, Exam: session.ExamIsRunning, LiveVideo: session.SaysLiveVideo),
            theme.Read,
            () => chat.UnreadCount,
            () =>
            {
                // Only in a room: a menu opened before a release names no room to message now.
                if (session.Admitted is not null)
                {
                    _ = chat.Reopen();
                }
            });
        WindowsStatusIcon status = _status;
        chat.Waiting += _ => status.Announce(StudentChatCopy.UnreadAnnouncement);
    }

    // Exam mode (W35-S11): Windows' own privacy settings read and the exam notice drawn as the Mac's (ADR-0091). The camera is the one this
    // computer lists first (ADR-0092), its frames sent through the session under the membership it holds. The microphone is this computer's
    // own, open only while a teacher listens (W57). The question asks the student about whichever of the two there is, and a computer with
    // neither is never asked (ADR-0094, W57-S1). No still is taken, and nothing of either is sent, while the screen's lock says locked (W50-S7, D168). Made where the tests make
    // it, so they drive this wiring.
    private Toesig.Agent.Core.Exam.ExamController Exam(ThemeCache theme, RelayConnection connection, Action<string> log, IScreenLock screenLock, string? noSound, string data)
    {
        Toesig.Agent.Core.Exam.PrivacySettings privacy = Toesig.Agent.Core.Exam.PrivacySettings.ForThisUser();
        _examQuestion = new WindowsExamQuestion(_ui!, theme.Read, WindowsExamMode.CameraList, WindowsExamMode.MicrophoneList, () => noSound, log);

        // What a child answers is kept for that exam alone (D297), and one from an exam long over is deleted now.
        var answers = new Toesig.Agent.Core.Exam.ExamAnswers(data, TimeProvider.System, log);
        answers.DropOld();
        (Toesig.Agent.Core.Exam.ExamController controller, _examNotice, _examCamera) = WindowsExamMode.Make(
            _ui!,
            theme.Read,
            () => (privacy.Camera(), privacy.Microphone()),
            WindowsExamMode.SessionCamera(MediaFoundationCamera.ForThisComputer(), () => _session, connection, TimeProvider.System, log, screenLock),
            _examQuestion,
            log,
            notice => _examMicrophone = WindowsExamMode.SessionMicrophone(ThisComputersMicrophone.Make, MediaFoundationAac.Open, privacy.Microphone, () => _session, connection, TimeProvider.System, log, screenLock)(notice),
            answers);
        _microphoneWatch = new MicrophoneWatch(controller, WindowsExamMode.MicrophoneList, TimeProvider.System);
        return controller;
    }

    // The browser extension's channel (W35-S14-AC2, AC3): this user's pipe, each frame checked by the channel and what it carries passed to
    // the session, which sends it only during a membership. The bridge is registered for this user's browsers first (RegisterForBrowsers).
    private void OpenExtensionChannel(ExtensionChannel extensions, AgentSession session, PolicyController policy)
    {
        string bridge = Path.Combine(AppContext.BaseDirectory, "Toesig.Bridge.exe");
        RegisterForBrowsers(bridge);

        // Which browser a connection is from, as Windows says: the program that started the bridge.
        // Only a client that is the installed bridge is asked about: another program of the student's that opened the pipe covers nothing.
        var arrivals = new ExtensionArrivals(TimeProvider.System, () => session.InMembership, log);
        ExtensionPipe pipe = _extensionPipe ?? throw new InvalidOperationException("the extension's pipe is made before the session");
        pipe.Opened += (connection, pid) => extensions.Opened(
            connection,
            pid != 0 && File.Exists(bridge) && string.Equals(BrowserLauncher.ImageOf(pid), bridge, StringComparison.OrdinalIgnoreCase) ? BrowserLauncher.Of(pid) : null);
        pipe.Received += (connection, frame) =>
        {
            bool heard = extensions.Speaks(connection);
            ExtensionInbound inbound = extensions.Accept(connection, frame);
            if (inbound is ExtensionRefused refused)
            {
                // The first refusal said, then one in a hundred with the count, so a flood never pushes the rest of the log out.
                if (extensions.Refused % 100 == 1)
                {
                    log($"a frame from the extension was refused: {refused.Reason} ({extensions.Refused} so far)");
                }

                return;
            }

            // Carried only from a connection a browser started and whose extension has said hello.
            if (extensions.Speaks(connection))
            {
                // An extension's first hello on its connection is given the room's policy at once, not at the next renewal; a hello said
                // again on the same connection is not, so no flood of hellos becomes a flood of policies.
                if (inbound is ExtensionHello && !heard)
                {
                    policy.Hello();
                    arrivals.Connected(extensions.NameOf(connection));
                }

                session.FromExtension(inbound, extensions.TokenOf(connection));
            }
        };
        pipe.Disconnected += extensions.Ended;
        pipe.Start();
    }

    // The bridge registered for every supported browser of this user's at each start, installed or not (W50-S1): only by an agent running
    // from the installed program folder, or in a development build whose hooks name a scratch key and folder; anywhere else nothing is
    // written and the log says so once, so no test or development build ever writes the user's own keys (as the Mac's agent since W48's
    // close-out). A registration that fails is said and the agent goes on, with the browsers then reported as not covered.
    private void RegisterForBrowsers(string bridge)
    {
        Toesig.Agent.Core.Install.InstallPlaces? places = null;
        try
        {
            places = Toesig.Agent.Core.Install.InstallPlaces.ForUser();
        }
        catch (InvalidOperationException)
        {
            // No program folder can be named for this user, so this agent is not the installed one.
        }

        NativeMessagingPlace? place = NativeMessagingPlace.For(AppContext.BaseDirectory, places?.Programs, places?.Data, DevelopmentHooks.BrowserRegistry, DevelopmentHooks.BrowserHosts);
        _ = NativeMessagingRegistration.AtStart(place, bridge, Microsoft.Win32.Registry.CurrentUser, log);
    }

    // ADR-0022's self-disable on a consent withdrawal: this copy's startup entry, the installed folder's supervisor whether this copy runs
    // from that folder or from a version folder beneath it after an update, removed and said; never another copy's.
    private static SelfDisable DisableThisCopy(Action<string> log)
    {
        string? programs = null;
        try
        {
            programs = Toesig.Agent.Core.Install.InstallPlaces.ForUser().Programs;
        }
        catch (InvalidOperationException)
        {
            // No program folder can be named for this user: only an entry beside this copy can be its own.
        }

        SelfDisable disabled = StartupEntry.DisableForUser(StartupEntry.SupervisorOf(AppContext.BaseDirectory, programs));
        log(disabled switch
        {
            SelfDisable.Removed => "the startup entry was removed, so Toesig does not start again when this user signs in",
            SelfDisable.NotRemoved => "the startup entry could not be removed, so Toesig will start again when this user signs in, and the household is told so",
            _ => "no startup entry of this copy's was there to remove",
        });
        return disabled;
    }

    // The updates (W35-S15, ADR-0085): run only for an agent installed in this user's program folder, its version folders beneath it; the
    // feed on its own schedule, five minutes after the start and every six hours after.
    private void StartUpdates(RelayConnection connection, AgentSession session)
    {
        string programs;
        try
        {
            programs = Toesig.Agent.Core.Install.InstallPlaces.ForUser().Programs;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (!Toesig.Agent.Core.Install.Installation.IsWithin(AppContext.BaseDirectory, programs))
        {
            log("the agent is not running from the installed program folder, so it does not update itself");
            return;
        }

        string said = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        Version running = Version.TryParse(said.Split('+')[0], out Version? parsed) ? parsed : new Version(0, 0, 0);
        // Plain invokers, never HttpClient, which would read a whole body into memory before the download's own size limit could apply.
        var pinned = new HttpMessageInvoker(AgentConnections.Handler(connection.Where, log));
        // Redirects are followed by the download step itself, to https alone, never by the handler (the security review of the whole of W35).
        var download = new HttpMessageInvoker(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(30) });
        var steps = new Toesig.Agent.Core.Update.WindowsUpdateSteps(connection.Where, connection.Store, pinned, download, running, () => session.InMembership, UpdateReady.Set, log);
        var updater = new Toesig.Agent.Core.Update.Updater(steps, programs, Path.Combine(Path.GetTempPath(), "toesig-updates"), TimeProvider.System, log)
        {
            RunningFrom = Path.GetFileName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)),
        };
        CancellationToken stop = _updatesStop.Token;
        _updates = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(Toesig.Agent.Core.Update.Updater.FirstCheck, stop).ConfigureAwait(false);
                while (!stop.IsCancellationRequested)
                {
                    // A restart waiting for a membership to end is tried every minute, so the new version starts soon after it does.
                    Toesig.Agent.Core.Update.UpdateOutcome outcome = await updater.CheckAsync().ConfigureAwait(false);
                    await Task.Delay(outcome == Toesig.Agent.Core.Update.UpdateOutcome.RestartPending ? TimeSpan.FromMinutes(1) : Toesig.Agent.Core.Update.Updater.Interval, stop).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // The agent is stopping.
            }
            finally
            {
                pinned.Dispose();
                download.Dispose();
            }
        });
    }

    public void Dispose()
    {
        _updatesStop.Cancel();
        try
        {
            _ = _updates?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // The updates' end, whatever it was, never keeps the rest from being put away.
        }

        _updatesStop.Dispose();
        _browserLook?.Dispose();
        _policy?.Dispose();
        _extensionPipe?.Dispose();
        _themeStop.Cancel();
        try
        {
            _themeRunning?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // The refresh's end, whatever it was, never keeps the rest from being put away.
        }

        _themeHttp?.Dispose();
        _themeStop.Dispose();
        _status?.Dispose();
        _notices?.Dispose();
        _chatPanel?.Dispose();
        _session?.Dispose();
        _withdrawalNotice?.Dispose();
        _microphoneWatch?.Dispose();
        _examQuestion?.Dispose();
        _examCamera?.Dispose();
        _examMicrophone?.Dispose();
        _examNotice?.Dispose();
        _source?.Dispose();
        _indicator?.Dispose();
        _ui?.Dispose();
    }
}

/// <summary>The agent's program: its one constant of its own.</summary>
internal static partial class Program
{
    // A crash's code for a link that ended without being stopped: any code but the supervisor's own is restarted after ten seconds.
    private const int LinkEndedOnItsOwn = 1;
}
