using Toesig.Agent.Core.Capture;

namespace Toesig.Agent.Core.Exam;

/// <summary>The exam's microphone as its controller drives it. Every member is safe from any thread; only <see cref="Close"/> waits, and never for long.</summary>
public interface IExamMicrophone
{
    /// <summary>
    /// Whether the microphone is, or may be, open: from the moment it is asked for until Windows has let it go, so a driver that will not
    /// close leaves it on, and an exam's end or a release is not confirmed (CLAUDE.md section 7). Read without waiting for anything.
    /// </summary>
    bool IsOn { get; }

    /// <summary>Why it would not open now, opening nothing: null when it would.</summary>
    string? Refuses();

    /// <summary>
    /// Starts to open it, waiting for nothing; the opening under way, or the one already open, when nobody has asked that one to stop.
    /// </summary>
    IMicrophoneOpening Begin();

    /// <summary>Asks it to stop, waiting for nothing: whatever is open or still opening closes itself, and nothing more is sent.</summary>
    void AskToStop();

    /// <summary>Asks it to stop and waits a little for Windows to let go; <see cref="IsOn"/> says whether it has.</summary>
    void Close();

    /// <summary>Raised, holding nothing and once it has been let go, when an open microphone stopped by itself: which opening, and why.</summary>
    event Action<IMicrophoneOpening, string>? StoppedOnItsOwn;

    /// <summary>
    /// Raised, holding nothing, each time an open microphone has taken what was heard: whether it was thrown away and why, and how long the
    /// microphone has been open. What was heard is never given.
    /// </summary>
    event Action<IMicrophoneOpening, ListenDiscard, TimeSpan>? Heard;
}

/// <summary>One opening of the microphone.</summary>
public interface IMicrophoneOpening
{
    /// <summary>
    /// Waits until the microphone is open (null) or is known not to open (why not). One that has not opened in time is asked to stop, and
    /// closes itself if it opens later.
    /// </summary>
    string? Wait();
}

/// <summary>Makes an encoder; none, with why, when this Windows has none.</summary>
public delegate ISoundEncoder? SoundEncoderMaker(out string? why);

/// <summary>
/// The exam's microphone on Windows (W57-S3, D292, as the Mac's audio service): open only while a teacher listens. Each opening has a thread
/// of its own, on which the device is opened, read and let go, so a slow driver holds up nothing but itself, and an encoder of its own, so
/// nothing of one listening is in the next. It opens only if its own door says so, asked before the device is touched and again before a
/// sample is kept: the exam's notice in sight and saying a teacher can listen, the screen unlocked, a membership held and Windows' own
/// settings allowing it (W9-S4-AC3's rule for the camera). Four times a second it takes what was heard, and hands it to the encoder only
/// if the screen was open and the notice in sight both at the look before and at this one; otherwise it throws it away, with whatever still
/// waits to be sent, so nothing heard behind a lock is sent then or later (W46-S3, D168). It stops itself when the notice is taken away, the
/// membership ends, Windows' settings refuse it, the device fails or gives nothing at all for five seconds, and says so once. The sound is
/// read, encoded, sent and thrown away: nothing looks at it, measures it or keeps it (W9-S5-AC7, ADR-0009).
/// </summary>
public sealed class ExamMicrophone : IExamMicrophone, IDisposable
{
    /// <summary>How often what was heard is taken, and so how much a chunk holds.</summary>
    public static readonly TimeSpan Turn = TimeSpan.FromMilliseconds(250);

    /// <summary>How long an opening may take, and how long the one before it may take to be let go.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>How long a close waits for Windows to let go.</summary>
    public static readonly TimeSpan LetGo = TimeSpan.FromSeconds(3);

    /// <summary>An open microphone gives packets in a silent room too: none at all for this long is one that has failed.</summary>
    public static readonly TimeSpan SilentFor = TimeSpan.FromSeconds(5);

    /// <summary>How often Windows' own switch is read again.</summary>
    public static readonly TimeSpan SettingsEvery = TimeSpan.FromSeconds(1);

    /// <summary>The most chunks still being written to the connection: past it, sound waits in the one bounded place.</summary>
    public const int MostSending = 4;

    private readonly Func<IMicrophoneSource> _source;
    private readonly SoundEncoderMaker _encoder;
    private readonly Func<NoticeSight> _notice;
    private readonly Func<HeldMembership?> _held;
    private readonly Func<IFrameSink?> _sink;
    private readonly Guid _tenant;
    private readonly Func<Guid?> _device;
    private readonly Func<PrivacyState> _privacy;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly IScreenLock? _screenLock;

    // The tests' own waits: how long an opening and a close are given, and how a turn is waited for (true when asked to stop meanwhile).
    private readonly TimeSpan _patience;
    private readonly TimeSpan _letGo;
    private readonly Func<Task, bool> _turn;

    // Every opening Windows has not yet let go, oldest first, and how many there are, for a reader that waits for nothing.
    private readonly Lock _gate = new();
    private readonly List<Opening> _openings = [];
    private volatile int _count;
    private uint _sequence;

    /// <param name="source">Makes the microphone, a new one for each opening.</param>
    /// <param name="encoder">Makes the encoder, a new one for each opening.</param>
    /// <param name="notice">What the exam notice allows: seen and saying a teacher can listen, drawn but not seen, or gone.</param>
    /// <param name="held">The membership this computer holds now, or none.</param>
    /// <param name="sink">Where its sound goes, the session; none when there is none yet.</param>
    /// <param name="tenant">The school's tenant.</param>
    /// <param name="device">This computer's device, as the connection knows it; none before it is enrolled.</param>
    /// <param name="privacy">Windows' own setting for the microphone.</param>
    /// <param name="time">The clock its sound is stamped by.</param>
    /// <param name="log">The agent's log, which is never told a device's name.</param>
    /// <param name="screenLock">The screen's lock. None in a test that has none.</param>
    public ExamMicrophone(Func<IMicrophoneSource> source, SoundEncoderMaker encoder, Func<NoticeSight> notice, Func<HeldMembership?> held, Func<IFrameSink?> sink, Guid tenant, Func<Guid?> device, Func<PrivacyState> privacy, TimeProvider time, Action<string> log, IScreenLock? screenLock = null)
        : this(source, encoder, notice, held, sink, tenant, device, privacy, time, log, screenLock, Patience, LetGo, stop => stop.Wait(Turn))
    {
    }

    internal ExamMicrophone(Func<IMicrophoneSource> source, SoundEncoderMaker encoder, Func<NoticeSight> notice, Func<HeldMembership?> held, Func<IFrameSink?> sink, Guid tenant, Func<Guid?> device, Func<PrivacyState> privacy, TimeProvider time, Action<string> log, IScreenLock? screenLock, TimeSpan patience, TimeSpan letGo, Func<Task, bool> turn)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(encoder);
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(privacy);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(turn);
        (_source, _encoder, _notice, _held, _sink, _tenant, _device, _privacy, _time, _log, _screenLock) = (source, encoder, notice, held, sink, tenant, device, privacy, time, log, screenLock);
        (_patience, _letGo, _turn) = (patience, letGo, turn);
    }

    public event Action<IMicrophoneOpening, string>? StoppedOnItsOwn;

    public event Action<IMicrophoneOpening, ListenDiscard, TimeSpan>? Heard;

    public bool IsOn => _count > 0;

    /// <summary>How many openings Windows has not let go, the one that waits for another included: for the tests.</summary>
    internal int Openings => _count;

    public string? Refuses() => Door(out _);

    public IMicrophoneOpening Begin()
    {
        lock (_gate)
        {
            if (_openings.Count > 0 && !_openings[^1].Over)
            {
                return _openings[^1];
            }

            var opening = new Opening(this, [.. _openings.Select(earlier => earlier.LetGoOf)]);
            _openings.Add(opening);
            _count = _openings.Count;
            opening.Start();
            return opening;
        }
    }

    public void AskToStop()
    {
        lock (_gate)
        {
            foreach (Opening opening in _openings)
            {
                opening.Ask();
            }
        }
    }

    public void Close()
    {
        Task[] going;
        lock (_gate)
        {
            going = [.. _openings.Select(opening => opening.LetGoOf)];
            foreach (Opening opening in _openings)
            {
                opening.Ask();
            }
        }

        if (!Task.WaitAll(going, _letGo))
        {
            _log("the exam microphone has not been let go yet, so it still counts as on");
        }
    }

    public void Dispose() => Close();

    // The door (D292): why the microphone may not open now, or null and whose sound it will be. Read at each use and never kept. The lock
    // before the notice, since a locked screen hides the notice too.
    private string? Door(out FrameIdentity? identity)
    {
        identity = null;
        if (ScreenLock.Read(_screenLock))
        {
            return MicrophoneCopy.Locked;
        }

        if (Sight() != NoticeSight.Seen)
        {
            return MicrophoneCopy.NoticeUnseen;
        }

        if (_held() is not { IsActive: true } membership)
        {
            return MicrophoneCopy.NotHeld;
        }

        if (_device() is not Guid device)
        {
            return MicrophoneCopy.NotEnrolled;
        }

        if (_privacy() != PrivacyState.Allowed)
        {
            return MicrophoneCopy.Refused;
        }

        identity = new FrameIdentity(_tenant, device, membership);
        return null;
    }

    private NoticeSight Sight()
    {
        try
        {
            return _notice();
        }
#pragma warning disable CA1031 // A notice that cannot say what it allows is taken as gone: the microphone fails closed.
        catch (Exception)
#pragma warning restore CA1031
        {
            return NoticeSight.Gone;
        }
    }

    // One opening: its thread, from asking the door to Windows having let go.
    private sealed class Opening(ExamMicrophone microphone, Task[] earlier) : IMicrophoneOpening
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _letGo = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<string?> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _sending;
        private int _lost;

        private volatile bool _closing;

        /// <summary>Whether it has been asked to stop.</summary>
        public bool Asked => _asked.Task.IsCompleted;

        /// <summary>Whether it hears nothing more: asked to stop, or stopped by itself, whether or not Windows has let the microphone go.</summary>
        public bool Over => Asked || _closing;

        /// <summary>Done once Windows has let the microphone go, or it was never opened.</summary>
        public Task LetGoOf => _letGo.Task;

        public void Ask() => _ = _asked.TrySetResult();

        public void Start() => new Thread(Run) { IsBackground = true, Name = "Toesig microphone" }.Start();

        public string? Wait()
        {
            int first = Task.WaitAny([_answer.Task, _asked.Task], microphone._patience);
            if (_answer.Task.IsCompleted)
            {
                return _answer.Task.Result;
            }

            Ask();
            return first < 0 ? MicrophoneCopy.TooSlow : MicrophoneCopy.Stopped;
        }

        private void Run()
        {
            IMicrophoneSource? source = null;
            ISoundEncoder? encoder = null;
            string? why = null;
            bool opened = false;
            try
            {
                why = Open(ref source, ref encoder, out FrameIdentity? identity);
                if (why is null)
                {
                    opened = true;
                    microphone._log("the exam microphone opened");
                    _ = _answer.TrySetResult(null);
                    why = Hear(source!, encoder!, identity!);
                }
            }
            catch (MicrophoneFailedException failure)
            {
                why = failure.Message;
            }
#pragma warning disable CA1031 // A microphone failing in a way nobody foresaw is said by its kind, and never ends the agent.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                why = MicrophoneCopy.Failed(failure.GetType().Name);
            }

            // Asked to stop is never stopping by itself, whatever else went wrong meanwhile.
            why = Asked ? null : why;

            // Said before Windows is waited for: a teacher who presses Listen meanwhile is given an opening of their own, never this one.
            _closing = true;
            Guarded(() => source?.Close(), "letting the microphone go");
            Guarded(() => encoder?.Dispose(), "letting the encoder go");
            lock (microphone._gate)
            {
                _ = microphone._openings.Remove(this);
                microphone._count = microphone._openings.Count;
            }

            _letGo.SetResult();
            microphone._log(!opened ? $"the exam microphone was not opened: {why ?? MicrophoneCopy.Stopped}" : why is null ? "the exam microphone closed" : $"the exam microphone stopped itself: {why}");
            _ = _answer.TrySetResult(why ?? MicrophoneCopy.Stopped);
            if (opened && why is not null)
            {
                Guarded(() => microphone.StoppedOnItsOwn?.Invoke(this, why), "telling the exam that the microphone stopped");
            }
        }

        // The device opened, or why not. Never beside an earlier one Windows has not let go; and the door asked again once a driver, which
        // may have taken its time, has answered.
        private string? Open(ref IMicrophoneSource? source, ref ISoundEncoder? encoder, out FrameIdentity? identity)
        {
            identity = null;
            if (Task.WaitAny([Task.WhenAll(earlier), _asked.Task], microphone._patience) < 0)
            {
                return MicrophoneCopy.TooSlow;
            }

            if (Asked)
            {
                return MicrophoneCopy.Stopped;
            }

            if (microphone.Door(out identity) is { } refused)
            {
                return refused;
            }

            if ((encoder = microphone._encoder(out string? none)) is null)
            {
                microphone._log($"the sound cannot be made on this Windows: {none ?? "no reason was given"}");
                return MicrophoneCopy.NoEncoder;
            }

            source = microphone._source();
            source.Open();
            return Asked ? MicrophoneCopy.Stopped
                : microphone.Door(out FrameIdentity? now) is { } since ? since
                : !ReferenceEquals(now!.Membership, identity!.Membership) ? MicrophoneCopy.NotHeld
                : null;
        }

        // Every quarter of a second until asked to stop (null) or stopping by itself (why).
        private string? Hear(IMicrophoneSource source, ISoundEncoder encoder, FrameIdentity identity)
        {
            var heard = new List<short>(SoundFrames.SampleRate);
            var waiting = new SoundBacklog();
            string? unreadable = null;
            ListenDiscard before = ListenDiscard.None;
            long since = microphone._time.GetTimestamp(), lastPacket = since, settingsRead = since;
            while (!microphone._turn(_asked.Task))
            {
                heard.Clear();
                if (source.Read(samples => heard.AddRange(samples)) > 0)
                {
                    lastPacket = microphone._time.GetTimestamp();
                }
                else if (microphone._time.GetElapsedTime(lastPacket) >= SilentFor)
                {
                    return MicrophoneCopy.Silent;
                }

                // Looked at once the sound is in hand, so what was heard lies between the look before and this one.
                if (!identity.Membership.IsActive || !ReferenceEquals(microphone._held(), identity.Membership))
                {
                    return MicrophoneCopy.NotHeld;
                }

                NoticeSight sight = microphone.Sight();
                if (sight == NoticeSight.Gone)
                {
                    return MicrophoneCopy.NoticeGone;
                }

                if (microphone._time.GetElapsedTime(settingsRead) >= SettingsEvery)
                {
                    settingsRead = microphone._time.GetTimestamp();
                    if (microphone._privacy() != PrivacyState.Allowed)
                    {
                        return MicrophoneCopy.Refused;
                    }
                }

                // The first quarter of a second after either is over was heard in part before that, and is thrown away for the reason it was.
                ListenDiscard now = ScreenLock.Read(microphone._screenLock) ? ListenDiscard.ScreenLocked : sight == NoticeSight.Seen ? ListenDiscard.None : ListenDiscard.NoticeOutOfSight;
                ListenDiscard dropped = now == ListenDiscard.None ? before : now;
                before = now;
                Guarded(() => microphone.Heard?.Invoke(this, dropped, microphone._time.GetElapsedTime(since)), "telling the exam what was thrown away");
                if (dropped != ListenDiscard.None)
                {
                    waiting.Clear();
                    continue;
                }

                encoder.Encode(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(heard), made => unreadable ??= waiting.Add(made));
                if (unreadable is not null)
                {
                    microphone._log($"the encoder's frames do not read: {unreadable}");
                    return MicrophoneCopy.Unreadable;
                }

                if (!Asked && Volatile.Read(ref _sending) < MostSending && waiting.Take() is { } chunk)
                {
                    Send(identity, chunk);
                }
            }

            return null;
        }

        // A chunk handed to the connection, framed as sound under the membership the microphone opened under; one that cannot go is
        // dropped, and said once.
        private void Send(FrameIdentity identity, byte[] chunk)
        {
            uint sequence = Interlocked.Increment(ref microphone._sequence);
            if (FrameEnvelope.Encode(FrameKind.Audio, identity, 0, sequence, microphone._time.GetUtcNow().ToUnixTimeMilliseconds(), true, 0, chunk) is not { } frame || microphone._sink() is not { } sink)
            {
                return;
            }

            _ = Interlocked.Increment(ref _sending);
            Task<bool> sending;
            try
            {
                sending = sink.SendFrameAsync(frame);
            }
            catch (Exception problem) when (problem is InvalidOperationException or ObjectDisposedException)
            {
                sending = Task.FromResult(false);
            }

            _ = sending.ContinueWith(
                sent =>
                {
                    _ = Interlocked.Decrement(ref _sending);
                    if ((sent.IsFaulted || sent.IsCanceled || !sent.Result) && Interlocked.Exchange(ref _lost, 1) == 0)
                    {
                        microphone._log("some of the exam's sound could not be sent");
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        private void Guarded(Action work, string what)
        {
            try
            {
                work();
            }
#pragma warning disable CA1031 // Nothing a driver or a listener throws here may leave the microphone's thread half finished or end the agent.
            catch (Exception problem)
#pragma warning restore CA1031
            {
                microphone._log($"{what} failed ({problem.GetType().Name})");
            }
        }
    }
}
