using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Extension;
using Toesig.Agent.Core.Membership;
using Toesig.Agent.Core.Surfaces;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Surfaces;

namespace Toesig.Agent.Tests;

/// <summary>
/// What the Windows sitting found that belongs to no one part of the agent (W60-S5, W60-S8-AC3): the log says when an exam starts and ends,
/// when its question is shown and how it was answered, and which browser's extension connected; the menu says that an exam is running and
/// that enhanced screen view is on; nothing says that a teacher can listen on a computer whose microphone has gone; and nothing the agent
/// says to anybody gives an amount of data (D332).
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class SittingFindingsTests
{
    private static readonly Guid _membership = Guid.Parse("99aabbcc-ddee-4ff0-8112-233445566778");
    private static readonly Guid _exam = Guid.Parse("aabbccdd-eeff-4001-8223-344556677889");
    private static readonly string[] _startEffects = [ExamController.CameraIndicatorShow, ExamController.CameraStart];
    private static readonly string[] _endEffects = [ExamController.MicStop, ExamController.CameraStop, ExamController.CameraIndicatorClear];
    private static readonly ThemeTokens _school = new("Ridge High", "#1a4d8f", "#ffffff", false, 1, null, null);

    private const string CanListen = "notice: Greenside High: your camera is on for this exam, and your teacher can listen at any time";
    private const string CannotListen = "notice: Greenside High: your camera is on for this exam, and your microphone is off";

    public static void Run(Harness h)
    {
        ExamLog(h);
        MicrophoneGone(h);
        Watch(h);
        Menu(h);
        Extensions(h);
        NoAmounts(h);
    }

    private static (ExamController Exam, ExamTests.Fakes Fake, List<string> Log) Started(ExamGrant? answer, bool start = true)
    {
        var fake = new ExamTests.Fakes { Answer = answer };
        List<string> log = [];
        var exam = new ExamController(fake.Notice, fake.Camera, fake.Mic, fake.Ask, () => (PrivacyState.Allowed, PrivacyState.Allowed), () => "Greenside High", log.Add);
        if (start)
        {
            Start(exam, _exam);
        }

        return (exam, fake, log);
    }

    private static void Start(ExamController exam, Guid session) =>
        _ = exam.StartAsync(new ExamStart(session, _membership, _startEffects, false), membership => membership == _membership).GetAwaiter().GetResult();

    // @ac(W60-S5-AC4)
    private static void ExamLog(Harness h)
    {
        h.Section("the log says how an exam's question was answered, and when the exam starts and ends, naming nobody (W60-S5-AC4, O27)");

        (ExamController exam, _, List<string> log) = Started(new ExamGrant(GrantState.Granted, GrantState.Refused));
        h.Expect(log.SequenceEqual(["the exam's question was answered: the camera allowed, the microphone refused", "an exam started: the camera is on, and a teacher cannot listen"]), $"the answer, then the start and what is on ({string.Join(" / ", log)})");
        Start(exam, _exam);
        h.Expect(log.Count == 2, "a start sent again for the same exam is not another start");
        _ = exam.End(Guid.NewGuid(), _endEffects);
        h.Expect(log.Count == 2, "nor is an end for another exam this one's");
        _ = exam.End(_exam, _endEffects);
        _ = exam.End(_exam, _endEffects);
        h.Expect(log.Count == 3 && log[2] == "the exam ended", "its end is said once");
        _ = exam.StopForRelease();
        h.Expect(log.Count == 3, "and a release with no exam running says nothing of one");

        (ExamController released, _, List<string> second) = Started(new ExamGrant(GrantState.Granted, GrantState.Granted));
        _ = released.StopForRelease();
        h.Expect(second.Count == 3 && second[1].EndsWith("the camera is on, and a teacher can listen", StringComparison.Ordinal) && second[2].StartsWith("the exam ended with the student's release", StringComparison.Ordinal), "an exam a release ended says so");
        h.Expect(!log.Concat(second).Any(line => line.Contains(_exam.ToString("D")[..8], StringComparison.OrdinalIgnoreCase) || line.Contains("Greenside", StringComparison.Ordinal)), "and no line names the exam, the school or anybody");
    }

    // @ac(W60-S5-AC5)
    private static void MicrophoneGone(Harness h)
    {
        h.Section("a microphone that has gone from the computer: nothing says that a teacher can listen until one is back (W60-S5-AC5, O33)");

        (ExamController exam, ExamTests.Fakes fake, _) = Started(new ExamGrant(GrantState.Granted, GrantState.Granted));
        h.Expect(exam.SaysMayListen && exam.MicrophoneMatters && fake.Events[^2] == CanListen, "with one, the notice and the icon say that a teacher can listen");
        exam.MicrophoneListed(true);
        int before = fake.Events.Count;
        exam.MicrophoneListed(true);
        h.Expect(fake.Events.Count == before, "a look that finds it still there draws nothing again");
        exam.MicrophoneListed(false);
        h.Expect(!exam.SaysMayListen && exam.SaysCameraOn && fake.Events[^1] == CannotListen && fake.Camera.IsOn, "gone: the notice says that the microphone is off, the icon says no more, and the camera is left as it was");
        before = fake.Events.Count;
        exam.MicrophoneListed(false);
        h.Expect(fake.Events.Count == before, "said once, however often it is looked for");
        h.Expect(exam.Listen(_exam, "span-1") == MicrophoneCopy.Gone && !fake.Mic.IsOn && fake.Mic.Begun == 0, "a teacher who presses Listen is told that this computer has no microphone now, and none is opened");
        Start(exam, _exam);
        h.Expect(!exam.SaysMayListen && fake.Events.Where(e => e.StartsWith("notice:", StringComparison.Ordinal)).Last() == CannotListen, "the same exam's start sent again does not say that a teacher can listen either");
        exam.MicrophoneListed(true);
        h.Expect(exam.SaysMayListen && fake.Events[^1] == CanListen, "back again: the notice says so first");
        h.Expect(exam.Listen(_exam, "span-2") is null && fake.Mic.IsOn, "and a teacher can listen");
        exam.MicrophoneListed(false);
        h.Expect(exam.SaysMayListen && !exam.MicrophoneMatters, "one that is open is its own to say when it stops, never the list's");
        exam.StopListening("span-2");

        exam.MicrophoneListed(false);
        Start(exam, Guid.NewGuid());
        h.Expect(exam.SaysMayListen, "the next exam's question looks for a microphone of its own, so nothing of the last exam's is kept for it");

        (ExamController stuck, ExamTests.Fakes refuses, _) = Started(new ExamGrant(GrantState.Granted, GrantState.Granted));
        refuses.Notice.Refuses = true;
        stuck.MicrophoneListed(false);
        h.Expect(stuck.SaysMayListen, "a notice that could not be drawn again leaves the icon saying what it still says");
        refuses.Notice.Refuses = false;
        stuck.MicrophoneListed(false);
        h.Expect(!stuck.SaysMayListen && refuses.Events[^1] == CannotListen, "and the next look puts both right");

        (ExamController refused, ExamTests.Fakes no, _) = Started(new ExamGrant(GrantState.Granted, GrantState.Refused));
        before = no.Events.Count;
        refused.MicrophoneListed(false);
        refused.MicrophoneListed(true);
        h.Expect(!refused.MicrophoneMatters && !refused.SaysMayListen && no.Events.Count == before, "one the student refused is never looked for, and plugging one in gives nobody leave to listen");
    }

    private static void Watch(Harness h)
    {
        h.Section("looked for every five seconds, only while it matters, and never opened (W60-S5-AC5)");

        var clock = new TestClock();
        (ExamController exam, ExamTests.Fakes fake, _) = Started(new ExamGrant(GrantState.Granted, GrantState.Granted), start: false);
        int looks = 0;
        int? listed = 1;
        bool throws = false;
        int? List(out string? why)
        {
            looks++;
            why = null;
            return throws ? throw new InvalidOperationException("the driver's own words") : listed;
        }

        using (new MicrophoneWatch(exam, List, clock))
        {
            clock.Advance(TimeSpan.FromSeconds(30));
            h.Equal(looks, 0, "with no exam, Windows is never asked");
            Start(exam, _exam);
            listed = 0;
            clock.Advance(TimeSpan.FromSeconds(5));
            h.Expect(looks == 1 && !exam.SaysMayListen, "in an exam that allows it, none found within five seconds of its going");
            listed = null;
            clock.Advance(TimeSpan.FromSeconds(5));
            h.Expect(looks == 2 && !exam.SaysMayListen, "a list that cannot be read says nothing new");
            throws = true;
            clock.Advance(TimeSpan.FromSeconds(5));
            throws = false;
            listed = 1;
            clock.Advance(TimeSpan.FromSeconds(5));
            h.Expect(looks == 4 && exam.SaysMayListen, "nor does one that fails, and the next look finds it back");
            listed = null;
            clock.Advance(TimeSpan.FromSeconds(5));
            h.Expect(looks == 5 && exam.SaysMayListen, "nor is a list that cannot be read taken for one with none in it");
            h.Expect(fake.Mic.Begun == 0, "and nothing was opened to find out");
        }

        clock.Advance(TimeSpan.FromSeconds(30));
        h.Equal(looks, 5, "and it looks no more once the agent stops it");
        string program = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "Program.cs"));
        h.Expect(program.Contains("new MicrophoneWatch(controller, WindowsExamMode.MicrophoneList, TimeProvider.System)", StringComparison.Ordinal) && program.Contains("_microphoneWatch?.Dispose();", StringComparison.Ordinal), "the agent watches its own exam with Windows' list, and stops watching when it ends (its wiring, checked as text)");
    }

    // @ac(W60-S5-AC5)
    private static void Menu(Harness h)
    {
        h.Section("the menu says that an exam is running and that enhanced screen view is on (W60-S5-AC5, O26, O36)");

        var assessment = new Admission(Guid.NewGuid(), CaptureScope.FullDesktop, "Grade 9 Mathematics", null);
        PanelContent exam = StudentPanel.Build(_school, new PanelSituation(true, assessment, Exam: true));
        h.Expect(exam.Lines.Contains("An exam is running.") && exam.StatusLabel == "Toesig - in an exam, your screen is being watched" && exam.Body.EndsWith("Your camera and microphone are off.", StringComparison.Ordinal), "an exam with neither device: said, in the menu and the label, with both still said to be off");
        PanelContent camera = StudentPanel.Build(_school, new PanelSituation(true, assessment, CameraOn: true, Exam: true));
        h.Expect(camera.Lines.Contains("An exam is running.") && camera.StatusLabel == "Toesig - in an exam, your screen and camera are being watched", "and with the camera on");
        h.Expect(StudentPanel.Build(_school, new PanelSituation(true, assessment with { Scope = CaptureScope.StudyWindows }, Exam: true)).StatusLabel == "Toesig - in an exam, your schoolwork is being watched", "in a study room, the schoolwork");
        PanelContent enhanced = StudentPanel.Build(_school, new PanelSituation(true, assessment, LiveVideo: true));
        h.Expect(enhanced.Lines.Contains("Enhanced screen view is on.") && !enhanced.Lines.Contains("An exam is running."), "enhanced screen view on: said in the bar's own words, and no exam");
        PanelContent plain = StudentPanel.Build(_school, new PanelSituation(true, assessment));
        h.Expect(plain.ExamLine is null && plain.LiveVideoLine is null, "neither is said where neither is so");
        PanelContent idle = StudentPanel.Build(_school, new PanelSituation(true, Exam: true, LiveVideo: true));
        h.Expect(idle.State == PanelState.NotInRoom && idle.ExamLine is null && idle.LiveVideoLine is null, "nor beside the words that nothing is being watched");
        string program = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "Program.cs"));
        h.Expect(Regex.Count(program, @"session\.ExamIsRunning") == 2 && Regex.Count(program, @"session\.SaysLiveVideo") == 2, "and the agent gives the icon both, in a room and out of one (its wiring, checked as text)");

        (ExamController running, _, _) = Started(new ExamGrant(GrantState.Refused, GrantState.Refused), start: false);
        h.Expect(!running.ExamIsRunning, "no exam: not running");
        Start(running, _exam);
        h.Expect(running.ExamIsRunning, "one whose student allowed nothing is running all the same");
        _ = running.End(_exam, _endEffects);
        h.Expect(!running.ExamIsRunning, "until it ends");
    }

    // @ac(W60-S5-AC4)
    private static void Extensions(Harness h)
    {
        h.Section("which browser's extension connected, named only in a room, and bounded (W60-S5-AC4, O37, D190)");

        var clock = new TestClock();
        List<string> log = [];
        bool inRoom = false;
        var arrivals = new ExtensionArrivals(clock, () => inRoom, log.Add);
        arrivals.Connected("Edge");
        h.Expect(log.Count == 1 && !log[0].Contains("Edge", StringComparison.Ordinal), "outside a room: that one connected, never which");
        inRoom = true;
        arrivals.Connected("Edge");
        arrivals.Connected("Chrome");
        h.Expect(log.Skip(1).SequenceEqual(["Toesig's extension connected from Edge", "Toesig's extension connected from Chrome"]), "in a room: each browser by its name");
        for (int again = 0; again < 200; again++)
        {
            arrivals.Connected("Edge");
        }

        h.Equal(log.Count, 3, "one that connects two hundred times more is not said again");
        clock.Advance(ExtensionArrivals.Quiet);
        arrivals.Connected("Edge");
        h.Equal(log.Count, 4, "until ten minutes have passed");
        string program = File.ReadAllText(Path.Combine(Repository.Root(), "src", "Toesig.Agent", "Program.cs"));
        h.Expect(program.Contains("arrivals.Connected(extensions.NameOf(connection));", StringComparison.Ordinal), "and the agent says it at an extension's first hello (its wiring, checked as text; the live run shows the line)");
    }

    [GeneratedRegex(@"\b[KMGT]i?B\b|\b(kilo|mega|giga|tera)(byte|bit)s?\b|\bdata (use|usage|allowance|bundle)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Amount();

    // @ac(W60-S8-AC3) Every string literal compiled into the programs a family runs, so a sentence added anywhere is read here too.
    private static void NoAmounts(Harness h)
    {
        h.Section("nothing the agent says gives an amount of data (W60-S8-AC3, D332)");

        h.Expect(Amount().IsMatch("up to 300 MB a day") && Amount().IsMatch("about two gigabytes") && !Amount().IsMatch("Your screen is being watched"), "the pattern catches an amount and passes other words (its positive control)");
        int read = 0;
        List<string> found = [];
        string Built(string project) => Path.Combine(Repository.Root(), "src", project, "bin", new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name, project == "Toesig.Supervisor" ? "net10.0" : "net10.0-windows", project + ".dll");
        foreach (string assembly in new[] { typeof(StudentPanelCopy).Assembly.Location, typeof(WindowsStatusIcon).Assembly.Location, Built("Toesig.Agent"), Built("Toesig.Supervisor"), Built("Toesig.Bridge") })
        {
            if (!File.Exists(assembly))
            {
                h.Expect(false, $"{Path.GetFileName(assembly)} is there to be read");
                continue;
            }

            using var file = new PEReader(File.OpenRead(assembly));
            MetadataReader metadata = file.GetMetadataReader();
            for (UserStringHandle at = MetadataTokens.UserStringHandle(1); !at.IsNil; at = metadata.GetNextHandle(at))
            {
                string text = metadata.GetUserString(at);
                read++;

                // The one line that does is the log's, about the size of a school's logo, which no screen shows.
                if (Amount().IsMatch(text) && !text.StartsWith("the school's logo is past ", StringComparison.Ordinal))
                {
                    found.Add(text);
                }
            }
        }

        h.Expect(read > 1500 && found.Count == 0, found.Count == 0 ? $"none of the {read} strings in the agent and its windows does" : $"found: {string.Join(" / ", found)}");
    }
}
