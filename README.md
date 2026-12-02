# Toesig Agent for Windows

The small program a family installs on their child's Windows computer so that the child's school can supervise study at
home. It is the Windows half of Toesig; the Toesig server and the rest of the product are not open source.

> **Status: first build.** Nothing here can be installed yet, there is no release, and no family should install a build
> from this repository. Everything below describes what the agent must do before anybody installs it, not what exists
> today.

## What it is, and what it is not

The rules the agent is built to keep:

- **It captures the screen only while a teacher has admitted the student to a monitored room.** Not before admission, not
  after release, not on a schedule and not because the computer happens to be connected.
- **It shows a persistent indicator on the screen whenever it is capturing**, so the student always knows.
- **It uses the camera or the microphone only in an exam a teacher has started**, after the student has been told, and never
  otherwise.
- **It is installed by a parent**, who reads a plain-language disclosure and consents before anything is captured. It
  installs for one Windows user, needs no administrator rights and can be removed from Settings > Apps at any time.
- **It never locks the computer or takes it away from the child**, and it does not act on the computer uninvited. The only
  exception is a block list the school sets before a session, which closes the applications it names during that session.
- **It is not hidden.** It appears under its own name in Settings > Apps and in Task Manager's Startup apps.

What it cannot do, said plainly:

- **It cannot make cheating impossible.** A second device, another Windows account on the same computer and a student who
  stops the program are all outside what it can see. In the last case the teacher sees the computer go offline, not what
  happened instead.
- **It sees only the Windows user it was installed for.** Other people's accounts on the same computer are never watched.

## How it connects

The agent talks to the school's Toesig server over an encrypted WebSocket and checks the server's certificate against
pinned keys. The server's address, the school and the pins come from the setup a parent completes with a code from the
school. They are never written into this source code.

Nothing a certificate names is fetched before its pin is checked, and no connection follows a redirect. When a pin names
the server's own key, as the school's server is set up to keep it, that is the whole check; when it names a certificate
authority's key instead, the server's certificate and any authority below the root must also be shown not revoked, or the
connection is refused. Enrolment
sends the code the parent typed, once, to the school's server, with the computer's name and the identifier described under
"What it keeps", and keeps the credential the server returns. Enrolment and these checks are built and tested against a
server inside the tests; setup's window, which takes the code, comes later.

Every message on that connection is described by [`protocol/schema.json`](protocol/schema.json), a JSON Schema generated
from the server's protocol package, with the protocol version it was copied at beside it. The agent carries that file byte
for byte, with a check that refuses any message that fails it and ignores, and counts, a kind of message it does not know
from a newer server. The connection to the relay feeds that check: it opens only with a credential kept for this school's
server and relay, the relay greets first and the agent answers with a hello the same file describes, and nothing acts on a
message before it passes.

Once it has answered the greeting, the agent sends a heartbeat at the cadence the relay names, held between five seconds and
a minute, each one checked against the same file. A relay that does not answer the connection within thirty seconds, or then
greet it within thirty more, is given up on, and so is one that acknowledges none of the agent's beats for its grace period,
held between two beats and five minutes: only the relay's acknowledgement of a beat shows the agent is being counted present.
After any ending but a stop, the agent tries again after a random delay that doubles with each failure, up to a minute, and
starts again from a second once a relay has acknowledged a beat, so computers that lost their connection together do not all
come back at once, and a relay that greets and closes at once is not tried again and again without pause. Picking up a room's
membership after a reconnect comes with the membership itself.

## How it runs

Two small programs, both running as the signed-in Windows user with no console window, and neither ever asking for
administrator rights: the agent, and a supervisor that starts it, starts it again ten seconds after it stops unexpectedly and
leaves it stopped when it stops on purpose. One of each runs in a user's session. When the user signs out or the computer shuts
down, Windows tells the agent, which stops cleanly, and the supervisor starts nothing while the session is ending. Each keeps a
small log under
`%LOCALAPPDATA%\Toesig`, held to a few megabytes, which says why it stopped. Both programs are built, and the development build's
tests start them on the computer that runs them; nothing installs them yet or starts them when someone signs in.

## What it keeps

When a parent completes setup, the school's server gives the agent a secret of its own, its device credential. The agent keeps
it encrypted with Windows' data protection (DPAPI) for the signed-in user, in `%LOCALAPPDATA%\Toesig\credential`, which
uninstalling removes, and never writes the secret itself to any file. It is kept for the server and relay it was enrolled with,
and an agent whose configuration is changed afterwards to name another sends it nowhere. To tell the school's server which
computer it is, the agent sends the computer's name and an identifier made from Windows' own for this installation of Windows
and the school's id: the same every time for that school, unrelated for any other school and never Windows' identifier itself.
Enrolment sends them, and the credential goes only to the relay and the server it was kept for.

## Building

You need Windows and the .NET SDK named in [`global.json`](global.json) (10.0).

```powershell
dotnet build Toesig.Agent.slnx
```

Every analyser warning is an error, and CI also checks formatting with
`dotnet format Toesig.Agent.slnx --verify-no-changes`. The tests are a console program with a harness of their own, so the build
restores no package from NuGet:

```powershell
dotnet run --project tests/Toesig.Agent.Tests
```

The agent takes no third-party package.

## Reporting a security problem

Please do not open a public issue. See [SECURITY.md](SECURITY.md).

## Contributing

This project is in its first build. Please open an issue before a pull request.

## Licence

[Apache License 2.0](LICENSE). The licence gives no right to use the Toesig name or logo (section 6).
