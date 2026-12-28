using System.Net;
using System.Text.Json;
using Toesig.Agent.Core.Connection;
using Toesig.Agent.Core.Extension;
using Toesig.Agent.Core.Theme;

namespace Toesig.Agent.Core.Policy;

/// <summary>An application on the student's screen that a room's block list names: its process, when that process started, and its name.</summary>
public sealed record ClosableApp(int Pid, long Started, string Name);

/// <summary>How a blocked application answered being asked to close.</summary>
public enum CloseOutcome
{
    /// <summary>It stayed on the screen (it refused, or it runs with administrator rights and Windows would not let it be asked).</summary>
    Stayed,

    /// <summary>Its process ended.</summary>
    Ended,

    /// <summary>
    /// Its windows left the screen and its process still runs, as one that sits in the notification area does: still open, as one that
    /// stayed is (W50-S6).
    /// </summary>
    Hidden,

    /// <summary>It was not asked: the policy ended, or the process is not the one matched.</summary>
    NotAsked,
}

/// <summary>Finds and closes the applications a room blocks; on Windows, <see cref="WindowsAppCloser"/>.</summary>
public interface IAppCloser
{
    /// <summary>The applications with a window on the student's screen that <paramref name="blocked"/> names.</summary>
    IReadOnlyList<ClosableApp> Matching(IReadOnlyList<string> blocked);

    /// <summary>
    /// Asks <paramref name="app"/> to close as its own close button would, if <paramref name="stillWanted"/> says so just before it is asked,
    /// and says how it answered within three seconds.
    /// </summary>
    CloseOutcome Close(ClosableApp app, Func<bool> stillWanted);

    /// <summary>Whether that very copy still runs, with a window on the screen or without one; false when Windows will not say.</summary>
    bool IsRunning(ClosableApp app);
}

/// <summary>
/// The room's policy on this computer (W35-S14-AC1, ADR-0018, ADR-0037, ADR-0069, as the macOS agent's PolicyController). The relay's
/// bundle waits until the admission's POLICY_APPLY names its membership; then the extension is given the web rules, renewed every ten
/// seconds against its thirty-second lease (so an agent that stops leaves nothing in force for long), given at once to an extension that
/// says hello, and cleared at the release; and the applications the room blocks are closed, asked to close as their own close button
/// would and never forced, the policy asked again just before each. Each running copy is asked once in a membership (D155, D165), told
/// apart by its process and when that process started: one that refuses (it has unsaved work, or runs with administrator rights, which
/// Windows will not let the agent ask) or hides in the notification area is still open, is never asked again while it runs and is never
/// reported as closed; a copy opened again is asked; a new membership starts afresh. The student is told every time, in the Mac's words, that
/// one was closed or that one still open is not allowed, and about one application not more than once in half a minute (W61-S13, the
/// owner's); a notice that could not be shown is tried again at the next pass. A released membership's policy is never put in force again, whatever arrives after. The policy ends with the
/// membership, not with the network: it is renewed through an outage. What the controller sends the extension goes in the order it was
/// decided, so a renewal can never land after the clear.
/// </summary>
public sealed class PolicyController : IDisposable
{
    /// <summary>How often the extension is given the policy again.</summary>
    public static readonly TimeSpan Renewal = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long after a notice about an application another about the same one is held (W61-S13, the owner's: "not more than once every half a
    /// minute, else they might just spam").
    /// </summary>
    public static readonly TimeSpan BetweenNotices = TimeSpan.FromSeconds(30);

    /// <summary>How long the extension keeps a policy it is not given again (ADR-0037 section 4).</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    /// <summary>The most applications one pass closes: a list that names more (a vendor's name, say) closes none, and is said.</summary>
    public const int MostClosedAtOnce = 10;

    // Names that only ever mean the student's own network.
    private static readonly string[] _privateSuffixes = [".local", ".localhost", ".lan", ".home.arpa", ".internal"];

    private readonly Func<byte[], Task<bool>> _toExtensions;
    private readonly IAppCloser? _closer;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly Func<ThemeTokens?> _theme;
    private readonly Func<string, string, bool>? _tell;
    private readonly Lock _gate = new();

    // The running copies asked to close in this membership, each by its process and when that process started (D155, D165): asked once,
    // never again while it runs. A copy opened again is another process, so it is asked; a new membership and a release forget them all.
    private readonly HashSet<(int Pid, long Started)> _asked = [];

    // Of those, the copies still open after they were asked (they stayed, or hid in the notification area with their program running), each
    // owed the notice that it is not allowed until that has been shown; each with the list that named it, since one with no window left on the
    // screen cannot be held to a list that has changed.
    private readonly Dictionary<(int Pid, long Started), (ClosableApp App, IReadOnlyList<string> Blocked)> _stillOpen = [];

    // When the student was last told about each application in this membership, by the clock nobody sets, and whether what they were told was
    // that it is still open and not allowed. Until W61-S13 it was which had been told of at all, and nothing was said a second time. A notice
    // that could not be shown is not one.
    private readonly Dictionary<string, (long At, bool StillOpen)> _lastTold = new(StringComparer.OrdinalIgnoreCase);

    // "Was closed" notices that could not be shown: tried again at the next pass, though the application has gone, as the Mac's are.
    private readonly HashSet<string> _closedOwed = new(StringComparer.OrdinalIgnoreCase);

    // What the log has said about this membership's notices, each line once rather than at every pass.
    private readonly HashSet<string> _saidOnce = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> _released = [];
    private RoomPolicy? _pending;
    private RoomPolicy? _active;
    private ITimer? _renewal;
    private Task _sending = Task.CompletedTask;
    private bool _saidTooWide;
    private bool _saidIgnored;
    private int _enforcing;
    private int _passes;
    private bool _disposed;

    /// <param name="toExtensions">Sends a frame to every extension that may hear it.</param>
    /// <param name="closer">Closes blocked applications; none when not given.</param>
    /// <param name="tell">Shows the student a notice, its title and its text, and says whether it was shown. With none, no notice is ever
    /// shown, and each is said in the log as not shown, so a composition that drops it is seen (the senior review of W50, R1). Both it and
    /// <paramref name="theme"/> have no default, so a caller that leaves either out does not build (the second round, Q2).</param>
    public PolicyController(Func<byte[], Task<bool>> toExtensions, IAppCloser? closer, TimeProvider time, Action<string> log, Func<ThemeTokens?>? theme, Func<string, string, bool>? tell)
    {
        ArgumentNullException.ThrowIfNull(toExtensions);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(log);
        _toExtensions = toExtensions;
        _closer = closer;
        _time = time;
        _log = log;
        _theme = theme ?? (() => null);
        _tell = tell;
    }

    /// <summary>
    /// An application the room blocks was closed, its process ended: its membership and its name, once for each copy that closed, and never
    /// for one still open (W50-S6).
    /// </summary>
    public event Action<Guid, string>? Closed;

    /// <summary>The policy in force, if any.</summary>
    public RoomPolicy? Active
    {
        get
        {
            lock (_gate)
            {
                return _active;
            }
        }
    }

    /// <summary>A policy bundle arrived: kept for the admission that names it, and put in force at once if its membership already is.</summary>
    public void Received(RoomPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ThemeTokens? theme = _theme();
        bool inForce;
        lock (_gate)
        {
            if (_released.Contains(policy.Membership) || _disposed)
            {
                return;
            }

            _pending = policy;
            inForce = _active?.Membership == policy.Membership;
            if (inForce)
            {
                if (Directive(policy, theme) is { } directive)
                {
                    _active = policy;
                    Send(directive);
                }
                else
                {
                    _log("a new policy for this room is too large for the extension's channel, so the one in force stays");
                    inForce = false;
                }
            }
        }

        if (inForce)
        {
            Enforce();
        }
    }

    /// <summary>The admission's POLICY_APPLY for <paramref name="membership"/>: null when the policy is in force, else why not.</summary>
    public string? Apply(Guid membership)
    {
        ThemeTokens? theme = _theme();
        lock (_gate)
        {
            if (_disposed)
            {
                return "the agent is stopping";
            }

            if (_released.Contains(membership))
            {
                return "this membership has been released, so its policy is never applied again";
            }

            if (_pending is null)
            {
                return "no policy bundle arrived for this membership";
            }

            if (_pending.Membership != membership)
            {
                return "the policy waiting here belongs to another membership, so it was not applied";
            }

            // Measured before anything is in force: rules the extension's channel cannot carry are failed, never acknowledged.
            if (Directive(_pending, theme) is not { } directive)
            {
                return "the room's web rules are too large for the extension's channel, so they were not applied";
            }

            // Another membership starts afresh (D165): nothing asked, told or owed yet. An edit to the same membership's list is not a fresh start.
            if (_active?.Membership != membership)
            {
                Forget();
                _saidTooWide = false;
                _saidIgnored = false;
            }

            _active = _pending;
            _renewal ??= _time.CreateTimer(_ => Renew(), null, Renewal, Renewal);
            Send(directive);
        }

        Enforce();
        return null;
    }

    /// <summary>The release's POLICY_LIFT for <paramref name="membership"/>: the extension cleared, nothing more closed, never in force again.</summary>
    public void Lift(Guid membership)
    {
        lock (_gate)
        {
            _ = _released.Add(membership);
            if (_pending?.Membership == membership)
            {
                _pending = null;
            }

            if (_active?.Membership != membership)
            {
                return;
            }

            _active = null;
            Forget();
            _renewal?.Dispose();
            _renewal = null;
            Send(Clear("released"));
        }
    }

    /// <summary>An extension's first hello on its connection: given the policy in force at once, rather than at the next renewal.</summary>
    public void Hello()
    {
        ThemeTokens? theme = _theme();
        lock (_gate)
        {
            if (_active is { } policy && Directive(policy, theme) is { } directive)
            {
                Send(directive);
            }
        }
    }

    /// <summary>
    /// The relay's egress check, passed to the extension during a membership (ADR-0037), once its address is checked again (ADR-0077
    /// decision 6: the schema copy holds only its prefix and length) and passed on as the agent read it, never as it arrived.
    /// </summary>
    public void Egress(string? nonce, string? url)
    {
        if (nonce is not { Length: >= 16 and <= 128 } || Usable(url) is not { } address)
        {
            _log("an egress check was refused: its address is not an absolute http or https address on a named public host without a user part");
            return;
        }

        lock (_gate)
        {
            if (_active is null)
            {
                return;
            }

            Send(Frame(writer =>
            {
                writer.WriteString("type", "egressCheck");
                writer.WriteString("nonce", nonce);
                writer.WriteString("url", address);
            }));
        }
    }

    /// <summary>
    /// An address the extension may be asked to fetch, as the agent reads it: absolute, http or https, no user part, and a named host with a
    /// dot that is not this computer's or its network's (no address written as numbers, no loopback, no .local, .lan, .home.arpa or
    /// .internal), so a check can never be
    /// turned into a probe of the student's own network. Null otherwise.
    /// </summary>
    public static string? Usable(string? url)
    {
        if (url is not { Length: > 0 and <= 2000 } || !Uri.TryCreate(url, UriKind.Absolute, out Uri? address)
            || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp) || address.UserInfo.Length > 0
            || address.HostNameType != UriHostNameType.Dns || address.IsLoopback || IPAddress.TryParse(address.IdnHost, out _))
        {
            return null;
        }

        string host = address.IdnHost.TrimEnd('.');
        return host.Contains('.', StringComparison.Ordinal) && !_privateSuffixes.Any(suffix => host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            && address.AbsoluteUri.Length <= 2000
            ? address.AbsoluteUri
            : null;
    }

    public void Dispose()
    {
        Task sending;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _renewal?.Dispose();
            _renewal = null;
            if (_active is not null)
            {
                _active = null;
                Send(Clear("agent_shutdown"));
            }

            sending = _sending;
        }

        try
        {
            _ = sending.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
            // The extension's lease lifts the policy within thirty seconds whatever this last frame met.
        }
    }

    private void Renew()
    {
        ThemeTokens? theme = _theme();
        lock (_gate)
        {
            if (_active is not { } policy || _disposed)
            {
                return;
            }

            if (Directive(policy, theme) is { } directive)
            {
                Send(directive);
            }
        }

        Enforce();
    }

    // The policy as the extension's PolicyDirective, or null when it is too large for the channel or does not meet the schema.
    private byte[]? Directive(RoomPolicy policy, ThemeTokens? theme)
    {
        byte[] directive = Frame(writer =>
        {
            writer.WriteString("type", "policy");
            writer.WriteString("membershipId", policy.Membership.ToString("D"));
            writer.WriteString("roomName", policy.RoomName.Length > 0 ? policy.RoomName : "this room");
            writer.WriteString("webMode", policy.WebMode);
            Strings(writer, "blockedDomains", policy.BlockedDomains);
            Strings(writer, "allowedDomains", policy.AllowedDomains);
            Strings(writer, "notifyDomains", policy.NotifyDomains);

            // None: the server's list would let it ask whether any extension of its choosing is installed, as with programs (W35-S13).
            Strings(writer, "vpnExtensionIds", []);
            writer.WriteString("titleDetail", policy.TitleDetail);
            writer.WriteString("expiresAt", (_time.GetUtcNow() + Lease).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteStartObject("theme");
            string name = theme?.DisplayName is { Length: > 0 } shown ? shown : "Toesig";
            writer.WriteString("displayName", name.Length > 120 ? name[..120] : name);
            writer.WriteString("accentColour", Colour(theme?.AccentColour) ?? "#1F4E79");
            if (Colour(theme?.ForegroundColour) is { } foreground)
            {
                writer.WriteString("foregroundColour", foreground);
            }

            writer.WriteEndObject();
        });
        if (directive.Length > LocalFraming.MaximumFrameBytes)
        {
            return null;
        }

        if (Outbound.Problem(directive, "PolicyDirective") is { } wrong)
        {
            _log($"the policy for the extension does not meet the schema ({wrong}), so it was not sent");
            return null;
        }

        return directive;
    }

    private static string? Colour(string? colour) =>
        colour is { Length: 7 } && colour[0] == '#' && colour[1..].All(char.IsAsciiHexDigit) ? colour : null;

    private static byte[] Clear(string reason) => Frame(writer =>
    {
        writer.WriteString("type", "clear");
        writer.WriteString("reason", reason);
    });

    // Queued behind what was sent before, so the extension hears frames in the order they were decided. Called holding the gate.
    private void Send(byte[] frame)
    {
        _sending = _sending.ContinueWith(_ => _toExtensions(frame), TaskScheduler.Default).Unwrap().ContinueWith(
            sent =>
            {
                if (sent.IsFaulted)
                {
                    _log($"a frame for the extension could not be written ({sent.Exception?.InnerException?.GetType().Name})");
                }
            },
            TaskScheduler.Default);
    }

    // One pass over the student's screen at a time, off the caller's thread: each running copy of a blocked application asked to close once
    // in a membership, the policy asked again just before each, the student told, and one still open
    // said and never reported as closed.
    private void Enforce()
    {
        if (_closer is null || Interlocked.Exchange(ref _enforcing, 1) == 1)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                Pass();
            }
#pragma warning disable CA1031 // A pass that meets something nobody foresaw ends, is said, and the next renewal tries again.
            catch (Exception error)
#pragma warning restore CA1031
            {
                _log($"closing the room's blocked applications failed ({error.GetType().Name}); the next pass tries again");
            }
            finally
            {
                Volatile.Write(ref _enforcing, 0);
                _ = Interlocked.Increment(ref _passes);
            }
        });
    }

    private void Pass()
    {
        if (Active is not { } policy)
        {
            return;
        }

        // A "was closed" notice that could not be shown at an earlier pass is shown now, though the application has gone (as the Mac's): the
        // student saw it vanish and is owed the reason.
        string[] owed;
        lock (_gate)
        {
            owed = [.. _closedOwed.Order(StringComparer.Ordinal)];
        }

        foreach (string name in owed)
        {
            TellClosed(policy, name);
        }

        // ADR-0097: an entry the rule refuses is left out as it stands, never trimmed into one it allows, and said once per membership. A
        // pass still running for the last membership can set the flag just after a new admission cleared it, which loses that admission's
        // one line, as it can _saidTooWide's; and a policy edited within a membership says nothing new. Both are only the log: the server
        // leaves such entries out of what it sends, and none is ever acted on.
        string[] blocked = [.. policy.BlockedApps.Where(BlockListRule.Allows)];
        if (blocked.Length < policy.BlockedApps.Count)
        {
            bool say;
            lock (_gate)
            {
                say = !_saidIgnored;
                _saidIgnored = true;
            }

            if (say)
            {
                _log($"{policy.BlockedApps.Count - blocked.Length} of the room's block-list entries are not acted on: an entry needs at least {BlockListRule.MinLettersOrDigits} letters or digits and no space at either end, or it would close more than it names");
            }
        }

        if (blocked.Length == 0)
        {
            return;
        }

        IReadOnlyList<ClosableApp> matched = _closer!.Matching(blocked);
        if (matched.Select(app => app.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() > MostClosedAtOnce)
        {
            bool say;
            lock (_gate)
            {
                say = !_saidTooWide;
                _saidTooWide = true;
            }

            if (say)
            {
                _log($"the room's block list names more than {MostClosedAtOnce} of the applications open, so none was closed: a list that wide is not acted on");
            }

            return;
        }

        bool StillWanted()
        {
            lock (_gate)
            {
                return !_disposed && _active?.Membership == policy.Membership;
            }
        }

        TellOfHidden(policy, matched);

        foreach (ClosableApp app in matched)
        {
            // Asked once in a membership (D155, D165): marked before it is asked, in the same check as the membership, so a copy that answers
            // with a save prompt and stays is never asked again while it runs (it was asked at every pass, and its prompt came back every ten
            // seconds), and nothing is asked once the membership has ended. A copy asked already and still open whose notice could not be
            // shown is told now instead.
            (int Pid, long Started) copy = (app.Pid, app.Started);
            bool ask;
            bool tellAgain;
            lock (_gate)
            {
                if (_disposed || _active?.Membership != policy.Membership)
                {
                    return;
                }

                ask = _asked.Add(copy);
                tellAgain = !ask && _stillOpen.ContainsKey(copy);
            }

            if (tellAgain)
            {
                TellNotAllowed(policy, app.Name, copy);
            }

            if (!ask)
            {
                continue;
            }

            CloseOutcome outcome = _closer.Close(app, StillWanted);
            if (outcome == CloseOutcome.Ended)
            {
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }
                }

                Closed?.Invoke(policy.Membership, app.Name);
                TellClosed(policy, app.Name);
            }
            else if (outcome is CloseOutcome.Stayed or CloseOutcome.Hidden)
            {
                // Still open: it refused (most likely to keep unsaved work), or hid in the notification area with its program running, which
                // on the Mac, where an application that has not ended has refused, is the same answer (the builder's, for the owner to
                // confirm). Never forced (ADR-0018), never asked again while it runs, never reported as closed; the student told, in
                // words, why it was asked and what to do.
                lock (_gate)
                {
                    if (_active?.Membership == policy.Membership)
                    {
                        _stillOpen[copy] = (app, policy.BlockedApps);
                    }
                }

                _log(outcome == CloseOutcome.Hidden
                    ? $"{app.Name} is blocked in this room: its windows left the screen and its program still runs, as one in the notification area does; it is still open: reported as not closed and not asked again while it runs"
                    : $"{app.Name} is blocked in this room and stayed on the screen (it refused, or runs with administrator rights, which Windows will not let the agent ask); it is reported as not closed and not asked again while it runs");
                TellNotAllowed(policy, app.Name, copy);
            }
            else
            {
                // Not asked (the policy ended, the process is not the one matched or its windows were not found again just then): nothing was
                // sent to it, so it has not had its one asking.
                lock (_gate)
                {
                    if (_active?.Membership == policy.Membership)
                    {
                        _ = _asked.Remove(copy);
                    }
                }

                if (!StillWanted())
                {
                    return;
                }
            }
        }
    }

    // Whether the student was told about this application less than half a minute ago. Called holding the gate.
    private bool ToldJustNow(string name) =>
        _lastTold.TryGetValue(name, out (long At, bool StillOpen) last) && _time.GetElapsedTime(last.At) < BetweenNotices;

    // Tells the student an application was closed and why, each time one is (W61-S13), while the membership stands; closed again within half
    // a minute of the last notice about it, it goes without one, and none is owed for it. One pass runs at a time, so none is shown twice. A
    // notice that could not be shown is said in the log once and is owed: tried again at the next pass, though the application has gone.
    private void TellClosed(RoomPolicy policy, string name)
    {
        lock (_gate)
        {
            _ = _closedOwed.Remove(name);
            if (_disposed || _active?.Membership != policy.Membership || ToldJustNow(name))
            {
                return;
            }
        }

        (string title, string text) = PolicyCopy.Closed(name, policy.RoomName);
        bool told = _tell?.Invoke(title, text) == true;
        lock (_gate)
        {
            if (_active?.Membership == policy.Membership)
            {
                if (told)
                {
                    _lastTold[name] = (_time.GetTimestamp(), false);
                }
                else
                {
                    _ = _closedOwed.Add(name);
                }
            }
        }

        if (told)
        {
            return;
        }

        SayOnce(policy, $"the student could not be told that {name} was closed: the notification could not be shown, so it is tried again at the next pass");
    }

    // One that hid in the notification area is on no list of what is on the screen, so a notice still owed for it is told here: held because
    // the student had just been told that another copy was closed, or not shown at the time (the senior review of W61). One that has ended
    // since is owed nothing, nor is one that the list, with an entry taken out of it since, may no longer name.
    private void TellOfHidden(RoomPolicy policy, IReadOnlyList<ClosableApp> matched)
    {
        KeyValuePair<(int Pid, long Started), (ClosableApp App, IReadOnlyList<string> Blocked)>[] owed;
        lock (_gate)
        {
            owed = [.. _stillOpen.Where(copy => !matched.Any(app => (app.Pid, app.Started) == copy.Key))];
        }

        foreach (((int Pid, long Started) copy, (ClosableApp app, IReadOnlyList<string> blocked)) in owed)
        {
            if (!blocked.Except(policy.BlockedApps, StringComparer.Ordinal).Any() && _closer!.IsRunning(app))
            {
                TellNotAllowed(policy, app.Name, copy);
                continue;
            }

            lock (_gate)
            {
                _ = _stillOpen.Remove(copy);
            }
        }
    }

    // Tells the student an application asked to close and still open is not allowed here, and to save their work and close it, once for each
    // running copy (D155, W46-S2-AC2 on the Mac). Told the same of another copy less than half a minute ago, they have been told; told that
    // one was closed, which does not say that this one is still open, they are told at the first pass after the half minute that finds it
    // still running (W61-S13). A notice that could not be shown is said in the log once and is tried again at the next pass that finds it open; the
    // application is never asked to close again for it.
    private void TellNotAllowed(RoomPolicy policy, string name, (int Pid, long Started) copy)
    {
        lock (_gate)
        {
            if (_disposed || _active?.Membership != policy.Membership)
            {
                return;
            }

            if (ToldJustNow(name))
            {
                if (_lastTold[name].StillOpen)
                {
                    _ = _stillOpen.Remove(copy);
                }

                return;
            }
        }

        (string title, string text) = PolicyCopy.NotAllowed(name, policy.RoomName);
        if (_tell?.Invoke(title, text) == true)
        {
            lock (_gate)
            {
                if (_active?.Membership == policy.Membership)
                {
                    _lastTold[name] = (_time.GetTimestamp(), true);
                    _ = _stillOpen.Remove(copy);
                }
            }

            return;
        }

        SayOnce(policy, $"the student could not be told that {name} is not allowed in this room: the notification could not be shown, so it is tried again at the next pass that finds it open");
    }

    // Says a line about this membership's notices once, rather than at every pass.
    private void SayOnce(RoomPolicy policy, string line)
    {
        bool say;
        lock (_gate)
        {
            say = _active?.Membership == policy.Membership && _saidOnce.Add(line);
        }

        if (say)
        {
            _log(line);
        }
    }

    // Everything held about a membership's applications, forgotten when another membership starts and at the release. Called holding the gate.
    private void Forget()
    {
        _asked.Clear();
        _stillOpen.Clear();
        _lastTold.Clear();
        _closedOwed.Clear();
        _saidOnce.Clear();
    }

    /// <summary>How many passes over the student's screen have ended, for the tests, which wait for one to end before reading what it did.</summary>
    internal int Passes => Volatile.Read(ref _passes);

    /// <summary>How many things the controller holds about this membership's applications (copies asked, notices told or owed), for the tests.</summary>
    internal int Kept
    {
        get
        {
            lock (_gate)
            {
                return _asked.Count + _stillOpen.Count + _lastTold.Count + _closedOwed.Count + _saidOnce.Count;
            }
        }
    }

    private static void Strings(Utf8JsonWriter writer, string name, IReadOnlyList<string> values)
    {
        writer.WriteStartArray(name);
        foreach (string value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }

    private static byte[] Frame(Action<Utf8JsonWriter> fields)
    {
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("localVersion", "1.0");
            fields(writer);
            writer.WriteEndObject();
        }

        return body.ToArray();
    }
}
