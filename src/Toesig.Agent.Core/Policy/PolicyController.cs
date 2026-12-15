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

    /// <summary>Its windows left the screen and its process still runs, as one that sits in the notification area does.</summary>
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
}

/// <summary>
/// The room's policy on this computer (W35-S14-AC1, ADR-0018, ADR-0037, ADR-0069, as the macOS agent's PolicyController). The relay's
/// bundle waits until the admission's POLICY_APPLY names its membership; then the extension is given the web rules, renewed every ten
/// seconds against its thirty-second lease (so an agent that stops leaves nothing in force for long), given at once to an extension that
/// says hello, and cleared at the release; and the applications the room blocks are closed, asked to close as their own close button
/// would and never forced, the policy asked again just before each. A released membership's policy is never put in force again, whatever
/// arrives after. An application that stays (one running with administrator rights, which Windows will not let the agent ask) is said and
/// never reported as closed. The policy ends with the membership, not with the network: it is renewed through an outage. What the
/// controller sends the extension goes in the order it was decided, so a renewal can never land after the clear.
/// </summary>
public sealed class PolicyController : IDisposable
{
    /// <summary>How often the extension is given the policy again.</summary>
    public static readonly TimeSpan Renewal = TimeSpan.FromSeconds(10);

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
    private readonly Lock _gate = new();
    private readonly HashSet<string> _closedNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _released = [];
    private RoomPolicy? _pending;
    private RoomPolicy? _active;
    private ITimer? _renewal;
    private Task _sending = Task.CompletedTask;
    private bool _saidTooWide;
    private bool _saidIgnored;
    private int _enforcing;
    private bool _disposed;

    /// <param name="toExtensions">Sends a frame to every extension that may hear it.</param>
    /// <param name="closer">Closes blocked applications; none when not given.</param>
    public PolicyController(Func<byte[], Task<bool>> toExtensions, IAppCloser? closer, TimeProvider time, Action<string> log, Func<ThemeTokens?>? theme = null)
    {
        ArgumentNullException.ThrowIfNull(toExtensions);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(log);
        _toExtensions = toExtensions;
        _closer = closer;
        _time = time;
        _log = log;
        _theme = theme ?? (() => null);
    }

    /// <summary>An application the room blocks was closed: its membership, its name, the room, and whether it is the first time this membership.</summary>
    public event Action<Guid, string, string, bool>? Closed;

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

            if (_active?.Membership != membership)
            {
                _closedNames.Clear();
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
            _closedNames.Clear();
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

    // One pass over the student's screen at a time, off the caller's thread: each blocked application asked to close, the policy asked
    // again just before each, the student told once per application per membership, and one that stays said and never reported as closed.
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
            }
        });
    }

    private void Pass()
    {
        if (Active is not { } policy)
        {
            return;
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

        foreach (ClosableApp app in matched)
        {
            CloseOutcome outcome = _closer.Close(app, StillWanted);
            if (outcome is CloseOutcome.Ended or CloseOutcome.Hidden)
            {
                bool first;
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    first = _closedNames.Add(app.Name);
                }

                if (outcome == CloseOutcome.Hidden)
                {
                    _log($"{app.Name} is blocked in this room: its windows left the screen and its program still runs, as one in the notification area does; the next pass closes them again if they return");
                }

                Closed?.Invoke(policy.Membership, app.Name, policy.RoomName, first);
            }
            else if (outcome == CloseOutcome.Stayed)
            {
                _log($"{app.Name} is blocked in this room and stayed on the screen (it refused, or runs with administrator rights, which Windows will not let the agent ask); it is reported as not closed");
            }
            else if (!StillWanted())
            {
                return;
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
