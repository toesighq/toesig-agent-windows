using System.Drawing;
using System.Runtime.Versioning;
using System.Text;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Exam;
using Toesig.Agent.Core.Theme;
using Toesig.Agent.Core.Video;
using Toesig.Agent.Surfaces;
#if TOESIG_DEVELOPMENT
using System.Security.Cryptography;
using Toesig.Agent.Core.Capture;
using Toesig.Agent.Core.Configuration;
using Toesig.Agent.Core.Enrolment;
using Toesig.Agent.Core.Membership;
#endif

namespace Toesig.Agent.Tests;

/// <summary>
/// @ac(W57-S1-AC1) @ac(W57-S1-AC2) @ac(W57-S1-AC4) @ac(W35-S11-AC1) @ac(W35-S11-AC3) What a child is asked about what this computer has
/// (W57-S1): both devices in the Mac's words, the camera alone as before, the microphone alone in words of its own, or nobody asked; what
/// Windows refuses said with which setting it is; and what the relay is told of each, the two reasons kept apart. Then the hello's word,
/// and the child's answer kept for its exam, so an agent that starts again asks nobody twice and opens no microphone nobody was asked
/// about. On the real window on this computer's screen; no camera and no microphone is opened, and none is listed but the tests' own.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class MicrophoneQuestionTests
{
    private const string Both = "Your teacher needs your camera and microphone for this exam";
    private const string CameraOnly = "Your teacher needs your camera for this exam";
    private const string MicrophoneOnly = "Your teacher needs your microphone for this exam";
    private const string OneExam = "This applies to this exam only. You will be asked again for the next one.";
    private const string Scan = "Before the paper opens you will be asked to move your camera around your workspace. Your teacher watches this live, and it shows your room and may show people in it.";
    private const string Kept = "Your exam is watched live and is not recorded by default. If your teacher sees something they want to keep, they can save the last few minutes.";
    private const string SayNo = "You can say no. Your teacher will be told, and you can talk to them about it.";
    private const string CameraScope = "Installing Toesig let your school see your screen. Your camera is separate, and it is only used during an exam you have been started into.";
    private const string MicrophoneScope = "Installing Toesig let your school see your screen. Your microphone is separate, and it is only used during an exam you have been started into.";
    private const string CameraNotAllowed = "This computer would not allow the camera. Your teacher has been told, and you can ask them what to do next.";
    private const string MicrophoneNotAllowed = "This computer would not allow the microphone. Your teacher has been told, and you can ask them what to do next.";
    private const string CameraSetting = "Windows' privacy settings do not let desktop apps use the camera. It can be turned on in Settings, under Privacy, Camera, \"Let desktop apps access your camera\".";
    private const string MicrophoneSetting = "Windows' privacy settings do not let desktop apps use the microphone. It can be turned on in Settings, under Privacy, Microphone, \"Let desktop apps access your microphone\".";

    private static readonly ThemeTokens _ridge = new("Ridge High", "#1a4d8f", "#ffffff", false, 1, null, null);
    private static readonly string[] _askBoth =
    [
        "Installing Toesig let your school see your screen. Your camera and microphone are separate, and they are only used during an exam you have been started into.",
        OneExam,
        "Your teacher can hear the room you are in, including people the camera cannot see and conversations elsewhere in your home.",
        Scan,
        Kept,
        SayNo,
    ];

    private static readonly string[] _askMicrophone =
    [
        MicrophoneScope,
        OneExam,
        "Your teacher can hear the room you are in, including people they cannot see and conversations elsewhere in your home.",
        Kept,
        SayNo,
    ];

    // What a computer has, what the child reads and what the relay is told: the plan's table (4.4), a row each, every exam scanning the room.
    private static readonly Row[] _rows =
    [
        new("a camera and a microphone", Has.Usable, Has.Usable, Both, _askBoth, "Allow camera and microphone", "Not now", null, null),
        new("a camera and no microphone", Has.Usable, Has.None, CameraOnly, [CameraScope, OneExam, Scan, Kept, SayNo], "Allow camera", "Not now", null, "this computer has no microphone"),
        new("a camera, and a microphone whose sound this Windows cannot make", Has.Usable, Has.NoEncoder, CameraOnly, [CameraScope, OneExam, Scan, Kept, SayNo], "Allow camera", "Not now", null, "this Windows cannot make the sound (it has no AAC encoder)"),
        new("a camera, and a microphone Windows refuses", Has.Usable, Has.Refused, CameraOnly, [CameraScope, OneExam, Scan, Kept, SayNo, MicrophoneNotAllowed, MicrophoneSetting], "Allow camera", "Not now", null, "Windows' privacy settings refuse the microphone to this agent"),
        new("a camera Windows refuses, and a microphone", Has.Refused, Has.Usable, CameraOnly, [CameraScope, OneExam, Scan, Kept, SayNo, CameraNotAllowed, CameraSetting], null, "OK", "Windows' privacy settings refuse the camera to this agent", "the student was not asked about the microphone, because Windows refuses the camera"),
        new("a camera Windows refuses, and no microphone", Has.Refused, Has.None, CameraOnly, [CameraScope, OneExam, Scan, Kept, SayNo, CameraNotAllowed, CameraSetting], null, "OK", "Windows' privacy settings refuse the camera to this agent", "this computer has no microphone"),
        new("no camera, and a microphone", Has.None, Has.Usable, MicrophoneOnly, _askMicrophone, "Allow microphone", "Not now", "this computer has no camera", null),
        new("no camera, and a microphone Windows refuses", Has.None, Has.Refused, MicrophoneOnly, [.. _askMicrophone, MicrophoneNotAllowed, MicrophoneSetting], null, "OK", "this computer has no camera", "Windows' privacy settings refuse the microphone to this agent"),
        new("neither", Has.None, Has.None, null, [], null, null, "this computer has no camera", "this computer has no microphone"),
        new("no camera, and a microphone whose sound this Windows cannot make", Has.None, Has.NoEncoder, null, [], null, null, "this computer has no camera", "this Windows cannot make the sound (it has no AAC encoder)"),
    ];

    private enum Has
    {
        Usable,
        Refused,
        NoEncoder,
        None,
    }

    public static void Run(Harness h)
    {
        Rows(h);
        Listed(h);
        Short(h);
        Largest(h);
        Hello(h);
        Record(h);
        Again(h);
        ANoTheServerHolds(h);
#if TOESIG_DEVELOPMENT
        string folder = Path.Combine(Path.GetTempPath(), "toesig-asked-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(folder);
        try
        {
            OverTheWire(h, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
#endif
    }

    private static void Rows(Harness h)
    {
        h.Section("the question that fits what this computer has, each window read whole, and what the relay is told of each answer (W57-S1-AC1, AC2, the plan's table)");

        using var ui = new InterfaceThread();
        foreach (Row row in _rows)
        {
            var said = new List<string>();
            using var question = Question(ui, row, said.Add);
            var asked = new ExamQuestion(Setting(row.Camera), Setting(row.Microphone), ScanRequired: true);
            if (row.Title is null)
            {
                Task<ExamGrant?> nobody = question.AskAsync(asked, CancellationToken.None);
                h.Expect(nobody.Wait(TimeSpan.FromSeconds(5)) && nobody.Result == new ExamGrant(GrantState.Unavailable, GrantState.Unavailable, row.NoCamera, row.NoMicrophone) && question.Shows == 0, $"{row.What}: nobody is asked, and both are said to be the computer's, each with why");
                h.Expect(said.SequenceEqual(["the exam's question was not shown: this computer has no camera; " + row.NoMicrophone]), "and the log says so, in the words the live run looks for");
                continue;
            }

            foreach (bool yes in new[] { true, false })
            {
                if (yes && row.Allow is null)
                {
                    continue;
                }

                Task<ExamGrant?> answer = question.AskAsync(asked, CancellationToken.None);
                QuestionDrawing? drawn = ExamQuestionTests.Drawn(question);
                if (!yes)
                {
                    h.Expect(drawn is not null && drawn.Title == row.Title && drawn.Sentences.SequenceEqual(row.Sentences) && drawn.Read.Contains((row.Title, System.Windows.Forms.AccessibleRole.Dialog)), $"{row.What}: \"{row.Title}\", and every sentence of it");
                    h.Expect(drawn is not null && drawn.Buttons.SequenceEqual(new[] { row.Refuse, row.Allow }.OfType<string>()) && drawn.Focused == row.Refuse && ExamQuestionTests.Laid(drawn, scrolled: drawn.Scrolls) && (!drawn.Scrolls || drawn.Area.Height < Roomy) && ExamQuestionTests.Inked(ui, question.Handle), $"with {(row.Allow is null ? "one button and nothing to allow" : $"\"{row.Allow}\" and \"{row.Refuse}\", which has the keyboard")}, {(drawn is { Scrolls: true } ? $"the words scrolling above them on a screen with only {drawn.Area.Height} to give" : "every sentence whole on this screen")}");
                }

                question.Press(yes ? row.Allow! : row.Refuse!);
                GrantState answered = yes ? GrantState.Granted : GrantState.Refused;
                var expected = new ExamGrant(row.NoCamera is null ? answered : GrantState.Unavailable, row.NoMicrophone is null ? answered : GrantState.Unavailable, row.NoCamera, row.NoMicrophone);
                h.Expect(answer.Wait(TimeSpan.FromSeconds(5)) && answer.Result == expected, $"\"{(yes ? row.Allow : row.Refuse)}\": the camera {ExamGrant.Wire(expected.Camera)} and the microphone {ExamGrant.Wire(expected.Mic)}{(expected.Detail is null ? "" : $", because {expected.Detail}")}");
            }
        }

        h.Expect(_rows.Select(row => (Device(row.Camera), Device(row.Microphone))).Distinct().Count() == 8 && ExamQuestionCopy.For(ExamDevice.RefusedByWindows, ExamDevice.RefusedByWindows, true)!.Allow is null, "every pair of what a computer can have is one of these, but both refused by Windows, which asks nothing as the camera's refusal does");
        h.Expect(ExamQuestionTests.EveryQuestion().Where(words => !words.Microphone && words.Title != MicrophoneOnly).All(words => words.Sentences.All(sentence => !sentence.Contains("can hear", StringComparison.Ordinal))), "and no question that cannot allow a microphone says that a teacher can hear the room");
        h.Expect(!ExamQuestionCopy.For(ExamDevice.Usable, ExamDevice.Usable, scanRequired: false)!.Sentences.Contains(Scan) && !ExamQuestionCopy.For(ExamDevice.None, ExamDevice.Usable, scanRequired: true)!.Sentences.Contains(Scan), "a scan is said only in an exam that has one, and never on a computer with no camera to scan with");
    }

    private static void Listed(Harness h)
    {
        h.Section("the microphones counted before the child is asked, and none opened or named; a list that cannot be read counts as none, with why (W57-S1-AC1)");

        using var ui = new InterfaceThread();
        foreach ((string what, MicrophoneLister microphones, string detail) in new (string, MicrophoneLister, string)[]
        {
            ("microphones that cannot be listed", Lister(null, "Windows' sound service is not running"), "this computer's microphones could not be listed: Windows' sound service is not running"),
            ("microphones that cannot be listed, for no reason given", Lister(null), "this computer's microphones could not be listed: no reason was given"),
            ("a list that fails", (out string? why) => throw new InvalidOperationException("the list failed"), "this computer's microphones could not be listed: the list failed (InvalidOperationException)"),
        })
        {
            using var question = new WindowsExamQuestion(ui, () => _ridge, Cameras(0), () => null, Settings(100), null, TimeSpan.Zero, null, microphones);
            Task<ExamGrant?> asked = question.AskAsync(new ExamQuestion(PrivacyState.Allowed, PrivacyState.Allowed, false), CancellationToken.None);
            h.Expect(asked.Wait(TimeSpan.FromSeconds(5)) && asked.Result == new ExamGrant(GrantState.Unavailable, GrantState.Unavailable, "this computer has no camera", detail) && question.Shows == 0, $"{what}: nobody is asked, and the relay is told why");
        }

        int listed = 0;
        using var silent = new WindowsExamQuestion(ui, () => _ridge, Cameras(0), () => null, Settings(100), null, TimeSpan.Zero, null, (out string? why) =>
        {
            why = null;
            return ++listed;
        }, () => "it has no AAC encoder");
        Task<ExamGrant?> mute = silent.AskAsync(new ExamQuestion(PrivacyState.Allowed, PrivacyState.Allowed, false), CancellationToken.None);
        h.Expect(mute.Wait(TimeSpan.FromSeconds(5)) && mute.Result is { Mic: GrantState.Unavailable } && listed == 0, "a Windows that cannot make the sound: the microphones are not even counted");

        using var listing = new ManualResetEventSlim();
        using var proceed = new ManualResetEventSlim();
        using var slow = new WindowsExamQuestion(ui, () => _ridge, Cameras(0), () => null, Settings(100), null, TimeSpan.Zero, null, (out string? why) =>
        {
            why = null;
            listing.Set();
            _ = proceed.Wait(TimeSpan.FromSeconds(10));
            return 1;
        });
        using var release = new CancellationTokenSource();
        Task<ExamGrant?> early = Task.Run(() => slow.AskAsync(new ExamQuestion(PrivacyState.Allowed, PrivacyState.Allowed, false), release.Token));
        bool was = listing.Wait(TimeSpan.FromSeconds(5));
        release.Cancel();
        proceed.Set();
        h.Expect(was && early.Wait(TimeSpan.FromSeconds(5)) && early.Result is null && ExamQuestionTests.NeverDrawn(slow, 0), "a release while the microphones are still being counted: the question is never drawn");

        // A hello says whether this Windows can make the sound, whatever this list says; the list is the development build's own, none, here.
#if TOESIG_DEVELOPMENT
        h.Expect(WindowsExamMode.MicrophoneList(out string? none) == 0 && none is null, "a development build lists no microphone, whatever is plugged in, until a test says which it is to have (D298)");
#else
        h.Expect(WindowsExamMode.MicrophoneList(out string? here) is >= 0 || here is { Length: > 0 }, "the list the agent asks counts this computer's microphones, or says why it cannot");
#endif
    }

    // What a screen has to give, from top to bottom at normal size, for every one of the questions to be whole at once. A laptop's 768 has less.
    private const int Roomy = 800;

    // The four with Windows' own setting in them are longer than a screen of 768 is tall. GitHub's own computer has such a screen, and so have
    // many families' laptops: there the words scroll and the buttons do not, and every other question is whole.
    private static void Short(Harness h)
    {
        h.Section("the questions at normal size on a laptop's 1366 by 768: whole, but for the four that name Windows' setting, whose words scroll above whole buttons (W57-S1-AC2)");

        using var ui = new InterfaceThread();
        foreach (Row row in _rows.Where(row => row.Title is not null))
        {
            using var question = Question(ui, row, _ => { }, () => new Rectangle(0, 0, 1366, 720));
            Task<ExamGrant?> asked = question.AskAsync(new ExamQuestion(Setting(row.Camera), Setting(row.Microphone), ScanRequired: true), CancellationToken.None);
            QuestionDrawing? drawn = ExamQuestionTests.Drawn(question);
            bool longest = row.Camera == Has.Refused || row.Microphone == Has.Refused;
            h.Expect(drawn is not null && drawn.Scrolls == longest && drawn.Area.Contains(drawn.Bounds) && ExamQuestionTests.Laid(drawn, scrolled: longest) && (!longest || drawn.Body.Height >= 20 * drawn.Line), $"{row.What}: {(longest ? "its words scroll, twenty lines or more in sight at once" : "whole")} ({drawn?.Bounds}, words {drawn?.Body.Height} high, a line {drawn?.Line})");
            question.Dispose();
            _ = asked.Wait(TimeSpan.FromSeconds(5));
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Largest(Harness h)
    {
        h.Section("the longest questions at Windows' largest text size on the small displays: the window inside the screen, its buttons whole and its words scrolling (W57-S1-AC2)");

        using var ui = new InterfaceThread();
        foreach (Row row in _rows.Where(row => row.What is "a camera and a microphone" or "a camera, and a microphone Windows refuses" or "no camera, and a microphone Windows refuses" or "no camera, and a microphone"))
        {
            foreach ((string display, Rectangle area) in new (string, Rectangle)[] { ("800 by 480", new(0, 0, 800, 480)), ("1920 by 1080 at 200%", new(0, 0, 960, 500)), ("1366 by 768 at 125%", new(0, 0, 1093, 574)) })
            {
                using var question = new WindowsExamQuestion(ui, () => _ridge, Cameras(row.Camera == Has.None ? 0 : 1), () => Typefaces.ForProcess(_ => { }), Settings(225), () => area, TimeSpan.Zero, null, Lister(1));
                Task<ExamGrant?> asked = question.AskAsync(new ExamQuestion(Setting(row.Camera), Setting(row.Microphone), ScanRequired: true), CancellationToken.None);
                QuestionDrawing? drawn = ExamQuestionTests.Drawn(question);
                h.Expect(drawn is not null && drawn.Title == row.Title && drawn.Area.Contains(drawn.Bounds) && ExamQuestionTests.Laid(drawn, scrolled: drawn.Scrolls) && drawn.Body.Height >= 2 * drawn.Line && ExamQuestionTests.Alive(ui, question.Handle), $"{row.What}, on {display}: inside the screen, the buttons whole and at least two lines of the words showing ({drawn?.Bounds}, words {drawn?.Body.Height} high, a line {drawn?.Line})");
                question.Dispose();
                _ = asked.Wait(TimeSpan.FromSeconds(5));
            }
        }

        h.Expect(ui.Faults == 0, "nothing on the interface thread failed throughout");
    }

    private static void Hello(Harness h)
    {
        h.Section("the hello says examMicrophone where this Windows can make the sound, beside live video and without it, and never where it cannot (W57-S1-AC1, W56-S11, trap 33)");

        static string Said(bool video, bool microphone)
        {
            byte[] hello = AgentHello.Build(Guid.NewGuid(), Guid.NewGuid(), "0.1.0", "DEVELOPER", "granted", null, "unknown", video, null, microphone);
            return AgentHello.Problem(hello) is { } problem ? problem : Encoding.UTF8.GetString(hello);
        }

        h.Expect(Said(true, true).Contains("\"capabilities\":[\"liveVideo\",\"examMicrophone\"]", StringComparison.Ordinal), "both");
        h.Expect(Said(false, true).Contains("\"capabilities\":[\"examMicrophone\"]", StringComparison.Ordinal), "the microphone alone, on a computer with no hardware video encoder");
        h.Expect(Said(true, false).Contains("\"capabilities\":[\"liveVideo\"]", StringComparison.Ordinal) && !Said(false, false).Contains("capabilities", StringComparison.Ordinal), "live video alone, and no list at all where there is nothing in it, as before");

        string marker = Path.Combine(Path.GetTempPath(), "toesig-sound-" + Guid.NewGuid().ToString("N"));
        try
        {
            h.Expect(EncoderCheck.Run(() => null, marker, "1.0.0", TimeSpan.FromSeconds(5), "Windows' own sound encoder") is null && EncoderCheck.Run(() => "it has no AAC encoder", marker, "1.0.1", TimeSpan.FromSeconds(5), "Windows' own sound encoder") == "it has no AAC encoder", "asked once as the agent starts, as live video's encoder is");
            h.Expect(Eventually.Reaches(() => File.Exists(marker) ? 0 : 1, 1), "and its marker goes once it has answered");
            File.WriteAllText(marker, "1.0.0");
            string? again = EncoderCheck.Run(() => null, marker, "1.0.0", TimeSpan.FromSeconds(5), "Windows' own sound encoder");
            h.Expect(again == "Windows' own sound encoder stopped the agent when it was last asked, so this version does not ask it again" && MicrophoneCopy.NoSound(again).Length <= 200, "one that took the agent down is not asked again by this version, and is named for what it is");
        }
        finally
        {
            File.Delete(marker);
        }
    }

    private static void Record(Harness h)
    {
        h.Section("the child's answer kept for its exam alone: whole or not at all, no more than a day, and nothing in it but the exam, the two answers and the time (W57-S1-AC4, D297)");

        string folder = Path.Combine(Path.GetTempPath(), "toesig-answer-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(folder, ExamAnswers.FileName);
        Guid exam = Guid.NewGuid();
        try
        {
            var clock = new TestClock();
            var said = new List<string>();
            var answers = new ExamAnswers(folder, clock, said.Add);
            h.Expect(answers.Read(exam) is null && !Directory.Exists(folder), "none before anybody answered, and nothing written by asking");
            var yes = new ExamAnswer(exam, GrantState.Unavailable, GrantState.Granted);
            answers.Keep(yes);
            h.Expect(answers.Read(exam) == yes && new ExamAnswers(folder, clock).Read(exam) == yes && answers.Read(Guid.NewGuid()) is null, "kept, read by an agent that starts again, and no answer to any other exam");
            string written = File.ReadAllText(file);
            h.Expect(written == $"{{\"exam\":\"{exam:D}\",\"camera\":\"UNAVAILABLE\",\"microphone\":\"GRANTED\",\"at\":{clock.GetUtcNow().ToUnixTimeMilliseconds()}}}" && Directory.GetFiles(folder).Length == 1, "in one small file that names no student, no school and no computer");

            Guid next = Guid.NewGuid();
            var no = new ExamAnswer(next, GrantState.Refused, GrantState.Refused);
            answers.Keep(no);
            h.Expect(answers.Read(exam) is null && answers.Read(next) == no, "the next exam's answer takes the last one's place");
            answers.Forget(exam);
            h.Expect(answers.Read(next) == no, "another exam's end does not forget it");
            answers.Forget(next);
            h.Expect(!File.Exists(file), "its own does, and the file goes");
            answers.Keep(no);
            answers.Forget();
            answers.Forget();
            h.Expect(!File.Exists(file), "so does a release");

            foreach ((string what, string content) in new (string, string)[]
            {
                ("a file cut short", written[..^20]),
                ("one that is empty", ""),
                ("one that is not JSON", "yes"),
                ("one with a state no answer has", written.Replace("GRANTED", "REQUESTED", StringComparison.Ordinal)),
                ("one with something more in it", written.Replace("\"at\"", "\"name\":\"x\",\"at\"", StringComparison.Ordinal)),
                ("one with a time that is no time", written.Replace($"{clock.GetUtcNow().ToUnixTimeMilliseconds()}", "9999999999999999", StringComparison.Ordinal)),
                ("one longer than any record", written + new string(' ', 600)),
            })
            {
                File.WriteAllText(file, content);
                h.Expect(answers.Read(exam) is null && !File.Exists(file), $"{what} is no record, and is deleted");
            }

            answers.Keep(yes);
            clock.Advance(ExamAnswers.Kept);
            h.Expect(answers.Read(exam) == yes, "a day later it still counts");
            clock.Advance(TimeSpan.FromMinutes(1));
            new ExamAnswers(folder, clock).DropOld();
            h.Expect(!File.Exists(file), "and after that it is deleted as the agent starts, though nobody asked for it");
            answers.Keep(yes);
            h.Expect(new ExamAnswers(folder, new TestClock()).Read(exam) is null, "one from a time to come, as after a clock set back, is no record");

            File.WriteAllText(file, written);
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                h.Expect(answers.Read(exam) is null, "one another program holds is no record, and throws nothing");
                answers.Keep(no);
                h.Expect(said.Count > 0 && said.TrueForAll(line => !line.Contains(folder, StringComparison.OrdinalIgnoreCase)), "and an answer that cannot be written is said in the log, by the kind of failure and never by a path");
            }
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    // Each restart is a new controller over the same folder, as a new agent is.
    private static void Again(Harness h)
    {
        h.Section("the agent started again in the middle of an exam: nobody asked twice, a no stays a no, and no camera or microphone opened that the child was not asked about here, whatever the server says (W57-S1-AC4, trap 5; W60-S3-AC1)");

        string folder = Path.Combine(Path.GetTempPath(), "toesig-again-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach ((string what, ExamGrant answer, bool given, GrantState camera, GrantState microphone) in new (string, ExamGrant, bool, GrantState, GrantState)[]
            {
                ("a yes to the microphone alone, the server saying nothing", new(GrantState.Unavailable, GrantState.Granted, CameraCopy.None), false, GrantState.Unavailable, GrantState.Granted),
                ("a yes to the microphone alone, the server saying the camera was allowed", new(GrantState.Unavailable, GrantState.Granted, CameraCopy.None), true, GrantState.Unavailable, GrantState.Granted),
                ("a yes to both, the server saying so", new(GrantState.Granted, GrantState.Granted), true, GrantState.Granted, GrantState.Granted),
                ("a yes to both, the server saying nothing", new(GrantState.Granted, GrantState.Granted), false, GrantState.Granted, GrantState.Granted),
                ("a yes to the camera alone, the server saying so", new(GrantState.Granted, GrantState.Unavailable, null, MicrophoneCopy.None), true, GrantState.Granted, GrantState.Unavailable),
                ("a no, the server saying nothing", new(GrantState.Refused, GrantState.Refused), false, GrantState.Refused, GrantState.Refused),
                ("a no, the server saying the camera was allowed", new(GrantState.Refused, GrantState.Refused), true, GrantState.Refused, GrantState.Refused),
            })
            {
                Guid exam = Guid.NewGuid();
                var first = new Agent(folder) { Answer = answer };
                _ = first.Start(exam, given: false);
                var second = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
                ExamStarted? back = second.Start(exam, given);
                h.Expect(first.Asked == 1 && second.Asked == 0 && back is not null && back.Grant.Camera == camera && back.Grant.Mic == microphone && second.Camera == (camera == GrantState.Granted), $"{what}: nobody is asked again, the camera is {ExamGrant.Wire(camera)} and the microphone {ExamGrant.Wire(microphone)}");
                bool told = !given || camera == GrantState.Refused;
                h.Expect(back!.ReportGrant == told && (second.Controller.Listen(exam, "span-1") is null) == (microphone == GrantState.Granted), $"{(told ? given ? "reported again, since the server has it wrong" : "reported again, since the first report may have been lost" : "not reported again, since the server has it")}, and a teacher can{(microphone == GrantState.Granted ? "" : "not")} listen");
                h.Expect(second.Notice == StudentExamCopy.Notice("Greenside High", StudentExamCopy.Allowance(back.Grant)), "the notice saying what was answered");
            }

            // As the server really sends it: the effects it is still owed and no others, which with no camera is the camera's start alone.
            foreach ((string what, GrantState said, bool hears) in new[] { ("a yes", GrantState.Granted, true), ("a no", GrantState.Refused, false) })
            {
                Guid exam = Guid.NewGuid();
                _ = new Agent(folder) { Answer = new(GrantState.Unavailable, said, CameraCopy.None) }.Start(exam, given: false);
                var second = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
                ExamStarted? back = second.Owed(exam, given: false);
                h.Expect(second.Asked == 0 && second.Notice == StudentExamCopy.Notice("Greenside High", hears ? ExamAllowance.MicOnly : ExamAllowance.Neither), $"{what} to the microphone alone, and a start that names the camera's start and not the notice: the notice is on the screen all the same, saying what was answered ({second.Notice})");
                h.Expect((second.Controller.Listen(exam, "span-1") is null) == hears, $"and a teacher can{(hears ? "" : "not")} listen");
                h.Expect(back is { Outcome: { Applied.Count: 0, Failed: [{ Effect: ExamController.CameraStart }] } }, "and only what the start named is reported");
            }

            Guid lost = Guid.NewGuid();
            var word = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            ExamStarted? taken = word.Start(lost, given: true);
            h.Expect(word.Asked == 1 && taken is { ReportGrant: true, Grant: { Camera: GrantState.Granted, Mic: GrantState.Granted } }, "no record, and the server's word that the camera was allowed: the child is asked, and what they answer now is what counts and is told");
            var since = new Agent(folder) { Answer = new(GrantState.Refused, GrantState.Refused) };
            h.Expect(since.Start(lost, given: true) is { ReportGrant: false, Grant.Camera: GrantState.Granted } && since.Asked == 0 && since.Camera, "and is followed after the next restart, with nobody asked");
            var asked = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            h.Expect(asked.Start(Guid.NewGuid(), given: false) is { Grant.Mic: GrantState.Granted } && asked.Asked == 1, "no record, and the server saying nothing: the child is asked, as for a new exam");

            Guid nothing = Guid.NewGuid();
            var none = new Agent(folder) { Answer = new(GrantState.Unavailable, GrantState.Unavailable, CameraCopy.None, MicrophoneCopy.None) };
            _ = none.Start(nothing, given: false);
            var plugged = new Agent(folder) { Answer = new(GrantState.Unavailable, GrantState.Granted, CameraCopy.None) };
            h.Expect(plugged.Start(nothing, given: false) is { Grant.Mic: GrantState.Granted } && plugged.Asked == 1, "an exam in which nobody was asked, there being nothing to ask about, leaves no record: a headset is asked about after a restart");

            Guid ended = Guid.NewGuid();
            var over = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            _ = over.Start(ended, given: false);
            _ = over.Controller.End(ended, [ExamController.MicStop, ExamController.CameraStop, ExamController.CameraIndicatorClear]);
            h.Expect(!File.Exists(Path.Combine(folder, ExamAnswers.FileName)), "the exam's end takes the record with it");
            var stops = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            _ = stops.Start(ended, given: false);
            _ = stops.Controller.StopForRelease();
            h.Expect(File.Exists(Path.Combine(folder, ExamAnswers.FileName)), "an agent that only stops keeps it, since that is what it is for");
            stops.Controller.ForgetAnswers();
            h.Expect(!File.Exists(Path.Combine(folder, ExamAnswers.FileName)), "and a release forgets it");

            Guid now = Guid.NewGuid();
            var willing = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            _ = willing.Start(now, given: false);
            var refused = new Agent(folder, PrivacyState.BlockedForApps, PrivacyState.BlockedForDesktopApps);
            h.Expect(refused.Start(now, given: true) is { Grant: { Camera: GrantState.Unavailable, Mic: GrantState.Unavailable, CameraDetail: CameraCopy.Refused, MicDetail: MicrophoneCopy.Refused } } && !refused.Camera, "a yes on record still opens nothing that Windows' own settings refuse now");
            var half = new Agent(folder, PrivacyState.Allowed, PrivacyState.BlockedForDesktopApps);
            h.Expect(half.Start(now, given: true) is { Grant: { Camera: GrantState.Granted, Mic: GrantState.Unavailable, MicDetail: MicrophoneCopy.Refused } } && half.Camera && !half.Controller.SaysMayListen, "the microphone alone refused by Windows: the camera carries on, and nothing says that a teacher can listen");

            // Released in the moment the child answers: the release forgets first, and the answer is written after it.
            willing.Controller.ForgetAnswers();
            var late = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            late.WhileAsked = () =>
            {
                _ = late.Controller.StopForRelease();
                late.Controller.ForgetAnswers();
            };
            h.Expect(late.Start(Guid.NewGuid(), given: false) is { ReportGrant: true } && late.Asked == 1 && !late.Camera && !File.Exists(Path.Combine(folder, ExamAnswers.FileName)), "an answer given as the student is released is reported and not kept");

            // The same for a room this computer has already left for another: its question comes down, and what the child answers in that
            // moment is not kept. A release of a room whose exam it is not touches neither.
            var left = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            bool? cancelled = null;
            left.WhileAsked = () =>
            {
                bool other = left.Controller.StopLeftOver(Guid.NewGuid()) && !left.TakenDown;
                cancelled = left.Controller.StopLeftOver(Agent.Held) && left.TakenDown && other;
            };
            h.Expect(left.Start(Guid.NewGuid(), given: false) is not null && cancelled is true && !left.Camera && left.Controller.Active is null && !File.Exists(Path.Combine(folder, ExamAnswers.FileName)), "a room left for another, released while its question is still up: the question is taken down, nothing opens, and no answer is kept");
            var kept = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            _ = kept.Start(Guid.NewGuid(), given: false);
            bool still = kept.Controller.StopLeftOver(Guid.NewGuid()) && File.Exists(Path.Combine(folder, ExamAnswers.FileName));
            h.Expect(still && kept.Controller.StopLeftOver(Agent.Held) && !File.Exists(Path.Combine(folder, ExamAnswers.FileName)), "and one released after it was answered: the answer is forgotten, and never by another room's release");

            // A power cut while a record was being written, and one that could not take its name.
            string unfinished = Path.Combine(folder, ExamAnswers.FileName + ".new");
            File.WriteAllText(unfinished, "{");
            var records = new ExamAnswers(folder, TimeProvider.System);
            records.DropOld();
            bool removed = !File.Exists(unfinished);
            _ = Directory.CreateDirectory(Path.Combine(folder, ExamAnswers.FileName));
            records.Keep(new ExamAnswer(Guid.NewGuid(), GrantState.Granted, GrantState.Granted));
            h.Expect(removed && !File.Exists(unfinished), "a record the power left unfinished goes as the agent starts, and one that could not be written leaves nothing behind");
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private static void ANoTheServerHolds(Harness h)
    {
        h.Section("a no that the server holds is final: nobody is asked, neither device opens and no answer is told, whatever the computer has on record (W49-S14)");

        string folder = Path.Combine(Path.GetTempPath(), "toesig-no-" + Guid.NewGuid().ToString("N"));
        string nothing = StudentExamCopy.Notice("Greenside High", ExamAllowance.Neither);
        try
        {
            // @ac(W49-S14-AC1)
            Guid fresh = Guid.NewGuid();
            var told = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            ExamStarted? no = told.ServerSaysNo(fresh);
            h.Expect(told.Asked == 0 && !told.Camera && !told.Microphone.IsOn && no is { ReportGrant: false, Grant: { Camera: GrantState.Refused, Mic: GrantState.Refused } }, "a new exam in which the server says no: the child is asked nothing, neither device opens and no answer of theirs is told");
            h.Expect(told.Notice == nothing && told.Controller.Listen(fresh, "span-1") is not null && !told.Controller.SaysMayListen, "the notice says that both are off, and a teacher cannot listen");
            h.Expect(no is { Outcome: { Applied: [ExamController.CameraIndicatorShow], Failed: [{ Effect: ExamController.CameraStart, Detail: "the student did not grant the camera for this session" }] } }, "and the server is told that the notice is up and the camera was not started");

            // @ac(W49-S14-AC1)
            Guid kept = Guid.NewGuid();
            _ = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) }.Start(kept, given: false);
            var again = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            ExamStarted? over = again.ServerSaysNo(kept, given: true);
            h.Expect(again.Asked == 0 && !again.Camera && over is { ReportGrant: false, Grant: { Camera: GrantState.Refused, Mic: GrantState.Refused } } && again.Notice == nothing && again.Controller.Listen(kept, "span-2") is not null, "over a yes on record: after a restart nothing opens, nobody is asked and nothing is told");

            // @ac(W49-S14-AC1)
            Guid running = Guid.NewGuid();
            var open = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            _ = open.Start(running, given: false);
            bool was = open.Camera && open.Controller.Listen(running, "span-3") is null && open.Microphone.IsOn;
            ExamStarted? stopped = open.ServerSaysNo(running, given: true, effects: [ExamController.CameraStart]);
            h.Expect(was && !open.Camera && !open.Microphone.IsOn && open.Notice == nothing && stopped is { ReportGrant: false, Outcome.Failed: [{ Effect: ExamController.CameraStart }] }, "over an exam that has both open: the camera and the microphone are closed and the notice says so, though the start names the camera alone");
            h.Expect(open.Looked == 0 && stopped is { Grant.Camera: GrantState.Refused }, "and with the camera on, no list of cameras is looked at: it is there");
            h.Expect(open.Controller.Listen(running, "span-4") is not null && !open.Microphone.IsOn, "and the microphone cannot be opened again");

            // @ac(W49-S14-AC1)
            h.Expect(open.Start(running, given: false) is { ReportGrant: false, Grant: { Camera: GrantState.Refused, Mic: GrantState.Refused }, Outcome.Failed.Count: 1 } && !open.Camera && open.Asked == 1, "the same exam's start again without the word changes nothing: the no holds, nobody is asked a second time and it is not told back to the server");

            // @ac(W49-S14-AC1)
            Guid remembered = Guid.NewGuid();
            _ = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) }.ServerSaysNo(remembered);
            var restarted = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            h.Expect(restarted.Start(remembered, given: false) is { Grant: { Camera: GrantState.Refused, Mic: GrantState.Refused } } && restarted.Asked == 0 && !restarted.Camera, "the server's no is kept as the child's own answer is: an agent started again asks nobody and opens nothing, whatever the start says");

            // @ac(W49-S14-AC1)
            Guid next = Guid.NewGuid();
            var after = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            _ = after.ServerSaysNo(Guid.NewGuid());
            h.Expect(after.Start(next, given: false) is { ReportGrant: true, Grant: { Camera: GrantState.Granted, Mic: GrantState.Granted } } && after.Asked == 1 && after.Camera, "and the next exam asks for itself");

            // A computer with no camera was asked about the microphone alone, so the server's no was never a no to a camera.
            // @ac(W49-S14-AC1)
            var without = new Agent(folder) { Answer = new(GrantState.Unavailable, GrantState.Granted, CameraCopy.None), NoCamera = true };
            Guid bare = Guid.NewGuid();
            ExamStarted? none = without.ServerSaysNo(bare);
            h.Expect(without.Asked == 0 && !without.Camera && none is { ReportGrant: false, Grant: { Camera: GrantState.Unavailable, Mic: GrantState.Refused, CameraDetail: CameraCopy.None } }, "on a computer with no camera the camera is never said to be refused");
            h.Expect(none is { Outcome.Failed: [{ Effect: ExamController.CameraStart, Detail: "the camera was not available on this computer (this computer has no camera)" }] }, "and the failed camera start gives the computer's reason, never the child's");

            // Where the cameras cannot be listed, that is what is said: not that there are none, and never that the child refused one.
            // @ac(W49-S14-AC1)
            var unlisted = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted), NoCamera = true, Why = CameraCopy.NotListed("the test's") };
            h.Expect(unlisted.ServerSaysNo(Guid.NewGuid()) is { Grant: { Camera: GrantState.Unavailable, Mic: GrantState.Refused, CameraDetail: var unread } } && unread == CameraCopy.NotListed("the test's"), "where the cameras cannot be listed, the computer says that and never that the child refused one");

            // A camera plugged in since the child was asked about the microphone alone was never one they refused.
            // @ac(W49-S14-AC1)
            Guid plugged = Guid.NewGuid();
            _ = new Agent(folder) { Answer = new(GrantState.Unavailable, GrantState.Refused, CameraCopy.None), NoCamera = true }.Start(plugged, given: false);
            var since = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
            h.Expect(since.ServerSaysNo(plugged, given: true) is { Grant: { Camera: GrantState.Unavailable, Mic: GrantState.Refused, CameraDetail: CameraCopy.NoneThen } } && since.Asked == 0 && !since.Camera, "a camera plugged in since the child was asked about the microphone alone, and after a restart, is not said to have been refused");

            // A camera the child was asked about stays one they were asked about, though it cannot be listed as the server's no arrives.
            // @ac(W49-S14-AC1)
            foreach (GrantState answered in (GrantState[])[GrantState.Granted, GrantState.Refused])
            {
                Guid own = Guid.NewGuid();
                _ = new Agent(folder) { Answer = new(answered, answered) }.Start(own, given: false);
                _ = new Agent(folder) { NoCamera = true }.ServerSaysNo(own, given: true);
                var back = new Agent(folder) { Answer = new(GrantState.Granted, GrantState.Granted) };
                h.Expect(back.Start(own, given: true) is { Grant: { Camera: GrantState.Refused, Mic: GrantState.Refused } } && back.Asked == 0 && !back.Camera, $"a child who had answered {(answered == GrantState.Granted ? "yes" : "no")} to a camera that could not be listed as the server's no arrived is still one who was asked about it, after a restart");
            }

            // One that Windows refused as the child was asked is said as that for as long as the agent holds it, never as one that was not there.
            // @ac(W49-S14-AC1)
            Guid shut = Guid.NewGuid();
            var barred = new Agent(folder, PrivacyState.BlockedForApps) { Answer = new(GrantState.Unavailable, GrantState.Refused, CameraCopy.Refused) };
            _ = barred.Start(shut, given: false);
            h.Expect(barred.ServerSaysNo(shut, given: true) is { Grant: { Camera: GrantState.Unavailable, Mic: GrantState.Refused, CameraDetail: CameraCopy.Refused } }, "a camera that Windows refused when the child was asked keeps that as its reason, and is never said to be refused by them");

            // @ac(W49-S14-AC1)
            using var ui = new InterfaceThread();
            h.Expect(_rows.All(row =>
            {
                using WindowsExamQuestion question = Question(ui, row, _ => { });
                return question.WhyNoCamera() == (row.Camera == Has.None ? CameraCopy.None : null);
            }), "the question itself says why there is no camera, and nothing where one is listed, one that Windows refuses included");
            using var unreadable = new WindowsExamQuestion(ui, () => _ridge, (out string? why) =>
            {
                why = "the test's";
                return null;
            }, () => null, IndicatorSettings.Windows, null, TimeSpan.Zero, null, Lister(1));
            using var failing = new WindowsExamQuestion(ui, () => _ridge, (out string? why) => throw new InvalidOperationException("the test's"), () => null, IndicatorSettings.Windows, null, TimeSpan.Zero, null, Lister(1));
            h.Expect(unreadable.WhyNoCamera() == CameraCopy.NotListed("the test's") && failing.WhyNoCamera() == CameraCopy.NotListed("the list failed (InvalidOperationException)"), "and a list that cannot be read says that it cannot, without failing");
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

#if TOESIG_DEVELOPMENT
    private static readonly Guid _member = Guid.Parse("ccddeeff-0011-4223-8445-566778899aab");

    private static void OverTheWire(Harness h, string folder)
    {
        h.Section("an exam over the wire on a computer with a microphone and no camera, as the agent builds exam mode with the real question: \"Allow microphone\" grants it and a teacher hears the room, a no does not, and an agent that starts again asks nobody (W57-S1, development build)");

        using var authority = new TestAuthority();
        LaunchConfiguration where = LaunchConfiguration.Create("https://" + TestAuthority.Host, "wss://" + TestAuthority.Host + "/ws", Guid.NewGuid().ToString("D"), [TestAuthority.PinOf(authority.Server)], authority.WriteRoot(folder)).Configuration
            ?? throw new InvalidOperationException("the test's configuration is refused");
        var store = new CredentialStore(Path.Combine(folder, "credential"));
        store.Save(where, Guid.NewGuid(), RandomNumberGenerator.GetBytes(32));
        string admit = LiveVideoTests.Admit(_member).Replace("SUPERVISED_STUDY", "ASSESSMENT", StringComparison.Ordinal);
        using var relay = new TestRelay(authority, TestRelay.Greeting("10", "300"), answer: text => LiveVideoTests.Field(text, "type") == "hello" ? admit : null);
        using var ui = new InterfaceThread();
        Guid exam = Guid.NewGuid(), refused = Guid.NewGuid();
        StandInMicrophones? device = null;

        void Agent(Action<WindowsExamQuestion, AgentSession> through, bool last)
        {
            var connection = new RelayConnection(where, store, "0.1.0", null, relay.Connect, null) { ScreenPermission = () => "granted", ExamMicrophone = true };
            using var question = new WindowsExamQuestion(ui, () => _ridge, Cameras(0), () => null, IndicatorSettings.Windows, null, TimeSpan.Zero, null, Lister(1));
            var source = new StandInMicrophones();
            device = source;
            AgentSession? session = null;
            ExamMicrophone? hears = null;
            (ExamController controller, WindowsExamNotice made, _) = WindowsExamMode.Make(
                ui,
                () => _ridge,
                () => (PrivacyState.Allowed, PrivacyState.Allowed),
                ask: question,
                microphone: notice => hears = WindowsExamMode.SessionMicrophone(source.Make, (out string? why) =>
                {
                    why = null;
                    return new StandInEncoder();
                }, () => PrivacyState.Allowed, () => session, connection, TimeProvider.System, _ => { })(notice),
                answers: new ExamAnswers(folder, TimeProvider.System));
            using WindowsExamNotice notice = made;
            using ExamMicrophone microphone = hears ?? throw new InvalidOperationException("no microphone was made");
            DisplayInfo[] displays = [new(0, "display", 1920, 1080, true)];
            using var built = new AgentSession(connection, where.Tenant, new LiveVideoTests.LineIndicator(), sink => new CaptureService(new LiveVideoTests.NoSource(), () => displays, sink, where.Tenant, () => connection.Device ?? Guid.Empty, TimeProvider.System, TimeSpan.FromHours(1)), _ => { }, exam: controller);
            session = built;
            using var stop = new CancellationTokenSource();
            Task<RelayResult> running = connection.RunAsync(stop.Token);
            string? hello = LiveVideoTests.Until(relay, "hello");
            h.Expect(hello is not null && hello.Contains("\"capabilities\":[\"examMicrophone\"]", StringComparison.Ordinal), "the hello says a teacher can listen");
            _ = LiveVideoTests.Until(relay, "admitAck");
            through(question, built);
            if (last)
            {
                relay.Send($$"""{"type":"release","membershipId":"{{_member:D}}","releasedAt":"2026-12-04T05:40:00.000Z","reason":"proctor","effects":["CAPTURE_STOP","INDICATOR_CLEAR"]}""");
                h.Expect(LiveVideoTests.Until(relay, "releaseAck") is not null && Eventually.Reaches(() => File.Exists(Path.Combine(folder, ExamAnswers.FileName)) ? 0 : 1, 1), "a release over the wire forgets the answer");
            }

            stop.Cancel();
            h.Expect(running.Wait(TimeSpan.FromSeconds(10)) && source.Misuse.Count == 0, "and the connection ends when the agent stops");
        }

        Agent(
            (question, built) =>
            {
                relay.Send(Begin(exam));
                h.Expect(ExamQuestionTests.Drawn(question) is { Title: MicrophoneOnly }, "the exam's start: the child is asked about the microphone");
                question.Press("Allow microphone");
                string? grant = LiveVideoTests.Until(relay, "examGrant");
                h.Expect(grant is not null && LiveVideoTests.Field(grant, "camera") == "UNAVAILABLE" && LiveVideoTests.Field(grant, "mic") == "GRANTED" && LiveVideoTests.Field(grant, "detail") == "this computer has no camera", "and allows it: the relay is told so, and why there is no camera");
                string? started = LiveVideoTests.Until(relay, "examStartAck");
                h.Expect(started is not null && started.Contains("the camera was not available on this computer (this computer has no camera)", StringComparison.Ordinal), "the camera's start failed with the camera's own reason");

                // The camera's start stays owed on a computer with no camera, so every reconnect brings the start again (trap 6).
                relay.Send(Listen(exam, "span-1"));
                h.Expect(Heard(relay), "a teacher listens, and hears the room");
                int shows = question.Shows;
                relay.Send(Begin(exam));
                _ = LiveVideoTests.Until(relay, "examStartAck");
                h.Expect(question.Shows == shows && built.MicrophoneIsOpen && Heard(relay), "the same exam's start again asks nobody, and the teacher goes on hearing the room");
            },
            last: false);

        Agent(
            (question, built) =>
            {
                relay.Send(Owed(exam));
                string? grant = LiveVideoTests.Until(relay, "examGrant");
                h.Expect(grant is not null && LiveVideoTests.Field(grant, "mic") == "GRANTED" && question.Shows == 0, "an agent that started again in that exam: nobody asked, and the answer told again");
                string? again = LiveVideoTests.Until(relay, "examStartAck");
                h.Expect(again is not null && !again.Contains("CAMERA_INDICATOR_SHOW", StringComparison.Ordinal), "the notice is drawn though the start did not name it, and only what it named is acknowledged");
                relay.Send(Listen(exam, "span-2"));
                h.Expect(Heard(relay), "and a teacher can listen");
            },
            last: false);

        // @ac(W49-S14-AC1)
        Agent(
            (question, built) =>
            {
                relay.Send(Owed(exam).Replace("\"grantAlreadyGiven\":false", "\"grantAlreadyGiven\":false,\"grantRefused\":true", StringComparison.Ordinal));
                List<string> heard = Through(relay, "examStartAck");
                h.Expect(question.Shows == 0 && !built.MayListen && !built.MicrophoneIsOpen && heard.Count > 0 && heard.All(text => LiveVideoTests.Field(text, "type") != "examGrant"), "the server's no over the wire, over a yes on record: nobody is asked, nothing opens and no answer is told");
                string ack = heard.Count > 0 ? heard[^1] : "";
                h.Expect(ack.Contains("this computer has no camera", StringComparison.Ordinal) && !ack.Contains("did not grant the camera", StringComparison.Ordinal), "and on this computer, which has no camera, the start's failure never says that the child refused one");
                relay.Send(Listen(exam, "span-0"));
                string? failed = LiveVideoTests.Until(relay, "listenFailed");
                h.Expect(failed is not null && LiveVideoTests.Field(failed, "detail") == "the microphone was not granted for this exam" && !built.MicrophoneIsOpen, "a teacher cannot listen");
                relay.Send(Begin(refused));
                h.Expect(ExamQuestionTests.Drawn(question) is { Title: MicrophoneOnly } && Eventually.Reaches(() => built.MicrophoneIsOpen ? 0 : 1, 1), "the next exam asks for itself, and nobody is heard meanwhile");
                question.Press("Not now");
                string? no = LiveVideoTests.Until(relay, "examGrant");
                // @ac(W49-S14-AC1)
                h.Expect(no is not null && LiveVideoTests.Field(no, "mic") == "REFUSED" && LiveVideoTests.Field(no, "camera") == "UNAVAILABLE", "a no is told as the child's, and the camera this computer does not have is not said to be refused");
                _ = LiveVideoTests.Until(relay, "examStartAck");
            },
            last: false);

        Agent(
            (question, third) =>
            {
                relay.Send(Owed(refused).Replace("\"grantAlreadyGiven\":false", "\"grantAlreadyGiven\":true", StringComparison.Ordinal));
                _ = LiveVideoTests.Until(relay, "examStartAck");
                relay.Send(Listen(refused, "span-3"));
                string? failed = LiveVideoTests.Until(relay, "listenFailed");
                h.Expect(question.Shows == 0 && !third.MayListen && failed is not null && LiveVideoTests.Field(failed, "detail") == "the microphone was not granted for this exam", "after another restart the no is still a no, though the server says it was allowed");
            },
            last: true);

        // A family's withdrawal while the exam runs: the link stops for good, and what the child answered goes with it.
        Guid withdrawn = Guid.NewGuid();
        Agent(
            (question, built) =>
            {
                relay.Send(Begin(withdrawn));
                _ = ExamQuestionTests.Drawn(question);
                question.Press("Allow microphone");
                _ = LiveVideoTests.Until(relay, "examStartAck");
                bool kept = Eventually.Reaches(() => File.Exists(Path.Combine(folder, ExamAnswers.FileName)) ? 1 : 0, 1);
                relay.Send(Listen(withdrawn, "span-4"));
                kept &= Heard(relay);

                // While the exam is being stopped the answer is written once more, as one given in that moment is.
                int written = 0;
                device!.WhileClosed = () =>
                {
                    new ExamAnswers(folder, TimeProvider.System).Keep(new ExamAnswer(withdrawn, GrantState.Unavailable, GrantState.Granted));
                    _ = Interlocked.Increment(ref written);
                };
                int told = 0;
                built.Withdrawn += (_, _) => Interlocked.Increment(ref told);
                relay.Send(AgentSessionTests.Withdraw());
                h.Expect(kept && Eventually.Reaches(() => Volatile.Read(ref told), 1) && Volatile.Read(ref written) == 1 && !File.Exists(Path.Combine(folder, ExamAnswers.FileName)) && !built.MicrophoneIsOpen && !built.MayListen, "consent withdrawn while a teacher listens: the microphone is let go, nobody can listen and the child's answer is kept no longer, one given in that very moment included");
            },
            last: false);
    }

    // Every text message the relay heard up to and including the first of one kind, or what it heard if none came.
    private static List<string> Through(TestRelay relay, string kind)
    {
        var heard = new List<string>();
        while (heard.Count < 30 && relay.Next() is { } text)
        {
            heard.Add(text);
            if (LiveVideoTests.Field(text, "type") == kind)
            {
                return heard;
            }
        }

        return [];
    }

    // Whether a chunk of sound reaches the relay, skipping the stills.
    private static bool Heard(TestRelay relay)
    {
        for (int i = 0; i < 40; i++)
        {
            if (relay.NextFrame() is not { } frame)
            {
                return false;
            }

            if (frame.Length > FrameEnvelope.HeaderBytes && frame[73] == 2)
            {
                return true;
            }
        }

        return false;
    }

    private static string Listen(Guid examSession, string span) =>
        $$"""{"type":"listenStart","examSessionId":"{{examSession:D}}","membershipId":"{{_member:D}}","spanId":"{{span}}"}""";

    private static string Begin(Guid examSession) =>
        $$"""{"type":"examStart","examSessionId":"{{examSession:D}}","membershipId":"{{_member:D}}","startedAt":"2026-12-04T05:00:00.000Z","windowEndsAt":"2026-12-04T06:00:00.000Z","effects":["CAMERA_INDICATOR_SHOW","CAMERA_START"],"scanRequired":false,"grantAlreadyGiven":false}""";

    // The start as the server sends it again to an agent that started again in the middle of the exam: only the effects it is still owed,
    // which on a computer with no camera is the camera's start alone.
    private static string Owed(Guid examSession) => Begin(examSession).Replace("\"CAMERA_INDICATOR_SHOW\",", "", StringComparison.Ordinal);
#endif

    private static WindowsExamQuestion Question(InterfaceThread ui, Row row, Action<string> log, Func<Rectangle>? area = null) =>
        new(ui, () => _ridge, Cameras(row.Camera == Has.None ? 0 : 1), () => Typefaces.ForProcess(_ => { }), Settings(100), area, TimeSpan.Zero, log, Lister(row.Microphone == Has.None ? 0 : 1), () => row.Microphone == Has.NoEncoder ? "it has no AAC encoder" : null);

    private static PrivacyState Setting(Has has) => has == Has.Refused ? PrivacyState.BlockedForDesktopApps : PrivacyState.Allowed;

    private static ExamDevice Device(Has has) => has switch
    {
        Has.Usable => ExamDevice.Usable,
        Has.Refused => ExamDevice.RefusedByWindows,
        _ => ExamDevice.None,
    };

    private static IndicatorSettings Settings(int percent) => new(() => false, () => percent);

    private static CameraLister Cameras(int count) => (out string? why) =>
    {
        why = null;
        return count;
    };

    private static MicrophoneLister Lister(int? count, string? reason = null) => (out string? why) =>
    {
        why = reason;
        return count;
    };

    private sealed record Row(string What, Has Camera, Has Microphone, string? Title, IReadOnlyList<string> Sentences, string? Allow, string? Refuse, string? NoCamera, string? NoMicrophone);

    // An agent over a folder: a controller of its own, its child, its notice and its devices.
    private sealed class Agent : IExamAsk, IExamNotice, IExamDevice
    {
        public static readonly Guid Held = Guid.NewGuid();

        public Agent(string folder, PrivacyState camera = PrivacyState.Allowed, PrivacyState microphone = PrivacyState.Allowed)
        {
            Microphone = new FakeMicrophone([]);
            Controller = new ExamController(this, this, Microphone, this, () => (camera, microphone), () => "Greenside High", null, new ExamAnswers(folder, TimeProvider.System));
        }

        public ExamController Controller { get; }

        public FakeMicrophone Microphone { get; }

        public ExamGrant? Answer { get; init; }

        public int Asked { get; private set; }

        public Action? WhileAsked { get; set; }

        /// <summary>A computer that lists no camera.</summary>
        public bool NoCamera { get; init; }

        /// <summary>Why a computer that lists no camera has none, where not because it has none.</summary>
        public string? Why { get; init; }

        /// <summary>How often the computer was asked why it has no camera.</summary>
        public int Looked { get; private set; }

        public string? WhyNoCamera()
        {
            Looked++;
            return NoCamera ? Why ?? CameraCopy.None : null;
        }

        /// <summary>Whether the question was taken down while it was up.</summary>
        public bool TakenDown { get; private set; }

        public bool Camera { get; private set; }

        public string? Notice { get; private set; }

        public bool IsShowing => Notice is not null;

        bool IExamDevice.IsOn => Camera;

        public ExamStarted? Start(Guid exam, bool given) => Start(exam, given, [ExamController.CameraIndicatorShow, ExamController.CameraStart]);

        /// <summary>A start naming only what the server is still owed: on a computer with no camera, its start alone (pendingExamFor).</summary>
        public ExamStarted? Owed(Guid exam, bool given) => Start(exam, given, [ExamController.CameraStart]);

        /// <summary>A start that says that the student has already said no (protocol 1.21).</summary>
        public ExamStarted? ServerSaysNo(Guid exam, bool given = false, IReadOnlyList<string>? effects = null) =>
            Controller.StartAsync(new ExamStart(exam, Held, effects ?? [ExamController.CameraIndicatorShow, ExamController.CameraStart], given, false, true), id => id == Held).GetAwaiter().GetResult();

        private ExamStarted? Start(Guid exam, bool given, IReadOnlyList<string> effects) =>
            Controller.StartAsync(new ExamStart(exam, Held, effects, given), id => id == Held).GetAwaiter().GetResult();

        public Task<ExamGrant?> AskAsync(ExamQuestion question, CancellationToken takenDown)
        {
            Asked++;
            using CancellationTokenRegistration down = takenDown.Register(() => TakenDown = true);
            WhileAsked?.Invoke();
            return Task.FromResult(Answer);
        }

        public string? Show(string line)
        {
            Notice = line;
            return null;
        }

        public string? Clear()
        {
            Notice = null;
            return null;
        }

        public string? Open()
        {
            Camera = true;
            return null;
        }

        public void Close() => Camera = false;
    }
}
