using System.IO.Pipes;
using System.Security.Principal;

// The bridge (W35-S14-AC5, ADR-0037): the browser starts it when the extension asks for the agent, and it copies bytes both ways between
// the browser's standard input and output and the agent's pipe for this Windows user, parsing nothing. Both ends speak the browser's own
// framing, so a frame passes through unchanged; the agent checks what it holds. It connects only to a pipe this user's own process made
// (PipeOptions.CurrentUserOnly), it ends when either side does, and at once when no agent is listening.
using WindowsIdentity self = WindowsIdentity.GetCurrent();
string name = $"Toesig.Extension.{self.User?.Value ?? "unknown"}";
#if TOESIG_DEVELOPMENT
// A development build's pipe is the test run's own, as its session locks are, so it never meets an installed agent's.
name += Environment.GetEnvironmentVariable("TOESIG_TEST_LOCK_SUFFIX") ?? "";
#endif

// With no agent listening there is no pipe of that name, and the bridge ends at once: the extension tries once a minute while it cannot
// reach Toesig (W49-S4), and none of those tries waits about. A pipe that is there and busy is waited for.
if (!Listening(name))
{
    return 1;
}

using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
try
{
    await pipe.ConnectAsync(5000).ConfigureAwait(false);
}
catch (Exception error) when (error is TimeoutException or IOException or UnauthorizedAccessException)
{
    // The agent is not running, or the pipe is not this user's: the browser sees the bridge end, and the extension says the agent is away.
    return 1;
}

using Stream input = Console.OpenStandardInput();
using Stream output = Console.OpenStandardOutput();
using var ended = new CancellationTokenSource();
Task toAgent = Copy(input, pipe, ended.Token);
Task toBrowser = Copy(pipe, output, ended.Token);
await Task.WhenAny(toAgent, toBrowser).ConfigureAwait(false);
await ended.CancelAsync().ConfigureAwait(false);
return 0;

// Whether a pipe of this name exists, found in the list of pipes without opening any; where the list cannot be read, connecting is tried.
static bool Listening(string name)
{
    try
    {
        return Directory.EnumerateFiles(@"\\.\pipe\", name).Any();
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
    {
        return true;
    }
}

static async Task Copy(Stream from, Stream to, CancellationToken cancel)
{
    try
    {
        await from.CopyToAsync(to, 64 * 1024, cancel).ConfigureAwait(false);
        await to.FlushAsync(cancel).ConfigureAwait(false);
    }
    catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException)
    {
        // Either side gone: the bridge ends.
    }
}
