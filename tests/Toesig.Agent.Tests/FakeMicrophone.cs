using Toesig.Agent.Core.Exam;

namespace Toesig.Agent.Tests;

/// <summary>
/// The microphone as the exam's controller sees it, for the tests of the controller alone; the real one is driven in MicrophoneTests. It can
/// be left opening, refuse, fail, not let go and stop by itself.
/// </summary>
internal sealed class FakeMicrophone(List<string>? events = null) : IExamMicrophone
{
    private Opening? _opening;

    public event Action<IMicrophoneOpening, string>? StoppedOnItsOwn;

    public event Action<IMicrophoneOpening, ListenDiscard, TimeSpan>? Heard
    {
        add { }
        remove { }
    }

    public bool IsOn { get; private set; }

    /// <summary>Why it would not open, before anything is opened.</summary>
    public string? Refusal { get; set; }

    /// <summary>Why it does not open once asked to.</summary>
    public string? Failure { get; set; }

    /// <summary>Left opening: nobody who waits for it is answered until it is let answer, or asked to stop.</summary>
    public bool Slow { get; set; }

    /// <summary>A driver that does not let go.</summary>
    public bool WillNotClose { get; set; }

    /// <summary>How many openings were begun.</summary>
    public int Begun { get; private set; }

    public string? Refuses() => Refusal;

    public IMicrophoneOpening Begin()
    {
        Begun++;
        events?.Add("microphone open");
        _opening = new Opening();
        IsOn = Failure is null;
        if (Failure is not null || !Slow)
        {
            _opening.Answer(Failure);
        }

        return _opening;
    }

    /// <summary>The opening under way answers that it is open.</summary>
    public void Answer() => _opening?.Answer(null);

    public void AskToStop()
    {
        _opening?.Answer(MicrophoneCopy.Stopped);
        IsOn = IsOn && WillNotClose;
    }

    public void Close() => AskToStop();

    /// <summary>It stops by itself, as one that was unplugged does.</summary>
    public void Stops(string why)
    {
        IsOn = false;
        StoppedOnItsOwn?.Invoke(_opening!, why);
    }

    private sealed class Opening : IMicrophoneOpening
    {
        private readonly TaskCompletionSource<string?> _answer = new();

        public void Answer(string? why) => _ = _answer.TrySetResult(why);

        public string? Wait() => _answer.Task.Wait(TimeSpan.FromSeconds(10)) ? _answer.Task.Result : "the test's microphone never answered";
    }
}
