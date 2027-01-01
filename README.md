# Toesig Agent for Windows

The small program a family installs on their child's Windows computer so that the child's school can supervise study at
home. It is the Windows half of Toesig; the Toesig server and the rest of the product are not open source.

> **Status: pre-release.** Releases are published on the
> [releases page](https://github.com/toesighq/toesig-agent-windows/releases). They are unsigned until code signing is in
> place (see the [code signing policy](#code-signing-policy)), so they are for review and for an install a school does in
> person with the family, and no family should install one on its own. What the agent collects, where it sends it and what
> it never does is in [PRIVACY.md](PRIVACY.md).

## What it is, and what it is not

The rules the agent is built to keep:

- **It captures the screen only while a teacher has admitted the student to a monitored room.** Not before admission, not
  after release, not on a schedule and not because the computer happens to be connected.
- **It shows a persistent indicator on the screen whenever it is capturing**, so the student always knows.
- **It uses the camera only in an exam a teacher has started**, after the student has been told and has allowed it, and never otherwise
  (an agent started again inside that exam opens it again only on the student's own answer, kept on the computer for that exam; without
  one it asks the student again, unless the school's server already holds a no, which it keeps to).
- **It opens the microphone only while a teacher listens**, in an exam a teacher has started, after the student has been told that the
  teacher can hear the room and has allowed it. A notice says for the whole of that exam that the teacher can listen. What is heard is
  sent to the school's server for the teacher: nothing on the computer keeps it, writes it down or works out what was said, and
  nothing is sent while the screen is locked or something covers the notice: the teacher is then told which of the two it is, and never
  what covered it. The server holds an exam's last five minutes in memory and keeps them only if the teacher
  flags a moment. A student who says no is never listened to.
- **In an assessment room it holds the last five minutes of the main display in memory**, on the school's server's request, and sends them
  only when a teacher flags a moment. It never writes them to a disk, and lets go of them when the student is released.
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
pinned keys. No server's address or pin is written into this source code. A setup that nobody gave a server finds it from a code that
carries the school's short name in front: it asks that name's own address under `toesig.co.za` for a card, which says the keys that the
server's certificate may carry and is signed by Toesig, and it sends neither the code nor anything about the computer until the card's
signature, name and dates are good and the server has proved that it holds the key the card names. The agent holds the public half of the key
that signs the cards; the private half is on no server and in no repository. Whoever installs the agent for a school may instead give setup
the address and the pins on its command line. The school need not be given: the enrolment code decides it, and when the code is redeemed the school's server
says which school it belongs to, which setup writes into the agent's configuration before the agent first runs. A school given on the
command line is used only when the server names none, and the code's school replaces one that differs.

Nothing a certificate names is fetched before its pin is checked, and no connection follows a redirect. When a pin names
the server's own key, as the school's server is set up to keep it, that is the whole check; when it names a certificate
authority's key instead, the server's certificate and any authority below the root must also be shown not revoked, or the
connection is refused. Enrolment sends the code the parent typed in setup's window, once, to the school's server, with the
computer's name and the identifier described under "What it keeps", and keeps the credential the server returns.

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

## How it captures

Only while the agent holds a room membership a teacher admitted it to: nothing else can start capture, and once the membership
is released nothing more is captured, even in the middle of a picture. The screen is captured with Windows' Desktop Duplication,
which a program running as the signed-in user may use with no extra permission and which draws no border. The agent asks Windows
for a picture only when one is due, at most every two seconds for each display (every second for a display a teacher is looking
at closely), and Windows says whether anything changed meanwhile, so a still screen costs almost nothing. A picture is made
smaller on the graphics card, brought to no wider than it is sent at (the width the school's server names: 800 pixels, or 1,600
when a teacher is looking closely, unless it names another; never wider than the display), compared with the last one sent, and sent only when enough of it changed, or at least every thirty
seconds so a quiet screen is told from a lost one. It is a JPEG made by Windows' own codec, in memory, and never written to disk. Up to
four displays, each on its own. A locked screen or Windows' secure desktop stops capture for as long as it lasts, and no earlier
picture is ever sent as current. Windows gives no picture of a screen until something on it is drawn, so a screen on which
nothing at all moves after capture begins, or resumes after a failure, has no picture until something does; the agent never draws on it to get one. A
rotated display is not captured yet rather than sent on its side. In a study room only the study browsers' windows are captured: Chrome, Edge and Firefox, each
known by its file name, the original name its signed version information declares and its publisher's signature as Windows checks
it, never by a window's title, so a renamed program is refused. Only the parts of their windows the student can see are kept and
everything else is black; with no study window there is a gap, never the whole desktop. Capture starts only when the relay admits the computer to a room, after the bar
below is on the screen, and stops when the room releases it.

Enhanced screen view is live video of every display, up to four, which a teacher may open for a few minutes in an assessment room. The
computer's own hardware encoder makes it, only for the room the computer is in, at most 3,840 pixels wide, 15 frames and 2,000,000
bits a second, which several displays share equally. A display that cannot be shown so stays in still pictures. The bar says "Enhanced screen view is on" before it starts and until it has stopped, also when made smaller, and it
stops when the teacher closes it, before a release is confirmed, at once on a lost connection (never resumed) and after ten and a half
minutes at most. A computer with no hardware encoder offers no video and tells the school so. Enhanced screen view itself is never recorded.

## A flagged moment, as video

In an assessment room, for a family whose consent names it, the school's server asks the agent to keep the last five minutes of the main
display. The agent makes video of it on the hardware encoder, at most 1,920 pixels wide, ten pictures a second and 800,000 bits a second, a
picture only when the screen changed and one a second while it is still, and holds it in this computer's memory: five minutes, and
after a flag what has still to be sent and stored, never more than 32 MB. **When a teacher flags, it sends what it holds and what comes after,
until the teacher stops.** When nobody flags, nothing of it leaves the computer. Two chunks are normally on their way at once and never more
than about 3 MB waits, so a heartbeat is behind no more than that, and a connection that drops loses nothing that is still held.

It is let go of before a release is confirmed, on a withdrawal, on an uninstall, at a sign-out and when the agent ends. Nothing is added
while the screen is locked or while the bar is not on it, and a supervised study room has none of it, whatever the server asks.

**It is never written to a disk by the agent**, and what is held is in memory locked in place (`VirtualLock`), which Windows does not write to
its page file; memory that Windows will not lock is not used. What that does not cover, said plainly: hibernation writes the whole of a
computer's memory to its drive, and only the drive's own encryption protects that; single pictures while they are made, the newest until
the next replaces it, and after a flag the few megabytes of video that wait to be sent are in ordinary memory and the graphics card's, which
Windows may page out; and a debugger that somebody set up on the computer can read any program of theirs. The agent asks Windows for no crash report
and no dump of its own processes.

A graphics driver that crashes the agent while it records does not do it twice: the supervisor starts the agent again, supervision goes on with
still pictures, that version records no more on that computer and a teacher who flags is told that the computer could not make the
video. Ends that nobody can explain, such as a power cut, stop it only after three in a row within a day of each other, and only until
Toesig starts a day or more later. A computer with no hardware encoder never offers it.

## What it reports about the computer

When the school's server asks, before an admission or during a room, the agent says whether something on the computer may mean
supervision is being worked around, as what it is and never more: a known VPN whose network adapter is carrying traffic or whose
program is running, a virtual machine (told from what the computer's firmware calls it, so a computer using Windows' own
virtualisation-based security is not called one) and a remote desktop session. It acts on none of them: nothing is closed, blocked or
changed. It looks only for the VPNs on its own list and names each by its own spelling, so it never sends the names of the family's
adapters or programs, and the server cannot make it ask about any other program. Remote access software is not reported, as it runs
whenever it is installed. The agent also checks its own files' signature when it starts and says what it found in every greeting to
the relay; that is a report, never proof.

During a room, and only then, it lists the applications in the student's taskbar, read afresh each time so one that quit is gone from
the next list: at admission, when the list changes (no more than every thirty seconds) and every five minutes otherwise. A window's
title is sent only in a room whose settings collect titles, such as an assessment; Windows lets the agent read titles without asking,
so such a room gets them, where the macOS agent sends none. An app known only by its window's title, as a Microsoft Store app can be
when minimised, is listed in any other room as "A Windows app, named only in a room that collects titles".

## The browser extension's channel

Toesig's browser extension reaches the agent through a small bridge program the browser starts for it, registered for the signed-in
Windows user only and for Toesig's extension alone, under the keys in that user's part of the registry that the browsers Toesig supports
read: Chrome's, Chromium's, Edge's and Mozilla's (Firefox's, which Tor Browser reads too; Toesig never covers Tor Browser). The Chromium
browsers' manifest names the extension by its id, and Firefox's, a file of its own, by its add-on ID. Every key is written at each start
whether or not its browser is installed, so a browser installed later finds the bridge. Only the agent installed in the user's program
folder writes them: a development build, or a package run from where it was unpacked, writes nothing for any browser. The bridge
copies bytes between the browser and a pipe that only that Windows user can open, reading nothing it carries; the agent asks every
process that connects who it runs as, and refuses another user's, another session's and one Windows will not identify.

Everything the extension sends is checked against the protocol before the agent reads it, and what it saw (a blocked request, a visit
to an AI site, the open tabs) goes to the school only while the computer is in a room: the address and title only where the room
collects titles, reduced to the site's domain by the agent itself where it does not, and paced so that nothing queues without end.
When the school asks, the agent lists each browser that has a window open and whether the extension is in it. It names the browser
by the program Windows says started the bridge, not by what the extension claims. This tells an ordinary computer's browsers apart;
it does not prove anything against someone who controls the computer.

During a room the school's server may also ask the extension, through the agent, to open an address the server names, to see whether
the browser's traffic leaves the computer the way the agent's does (a VPN can make them differ). The agent passes on only an http or
https address whose host is a name with a dot in it, never an address written as numbers, this computer's own or a name ending in
.local, .lan, .home.arpa or .internal; it does not look the name up first. The site at that address sees the computer's public IP
address, as with any page the browser opens.

## A room's rules

When a room is admitted with its rules, the agent gives them to the browser extension, gives them again every ten seconds (the
extension drops rules it is not given again within thirty, so an agent that stops leaves nothing in force for long), and clears them at
the release. A released room's rules are never applied again. Applications the room blocks are asked to close as their own close button
would, so they can save or ask first; nothing is ever forced, Windows' own shell (its programs of those names in Windows' own folder)
and the agent's programs are never touched, and a list that would close open applications of more than ten different names closes none.
Each running copy is asked once while the student is in the room, so an application with unsaved work does not ask to save every ten
seconds; a copy opened again is asked again. One that stays (it refused, or runs with administrator rights, which Windows will not let
the agent ask) or hides in the notification area with its program still running is still open: it is not asked again while it runs, it
is never reported as closed and the agent's log says so. The student is told in a notice of Toesig's own, in the macOS agent's words, each time:
that it was closed, or that it is not allowed in the room and to save their work and close it. About the same application they are told not
more than once in half a minute. A notice that could not be shown is tried again ten seconds later.

## What it shows

While a screen is captured, a bar at the top of the screen says so: the room, the school supervising the computer, and anything
else a teacher's view adds, in the school's colours. It never takes the keyboard and has no close button; another program that hides,
moves, lowers or fades it is refused, and anything that takes it off the screen anyway is noticed within a second and the bar put
back. The agent asks Windows whether the bar can really be seen (not minimised, not covered, not on another desktop) rather than
trusting that it was shown. That is noticed and put right, not impossible: a program can still cover the whole screen. It is drawn
with Windows Forms, part of .NET, chosen because it costs a few megabytes and nothing at rest. An admission shows the bar before capture starts,
and capture is refused if the bar cannot be seen; a release stops capture before the bar is taken away.

A student on a small screen may make the bar smaller, to one line that still names the school and says it can see this screen, and
may drag it elsewhere on the main display; nothing lets them close or hide it. Only the student's own mouse, touch or pen does
either: a click or a drag another program sends is refused. The bar is full again whenever what it says changes, each admission starts
it full at the top centre, and when something has hidden it the watchdog puts it back at the top centre.

The school's name, colours and logo come from the school's server with the computer's own credential, once an hour, and are kept on
the computer for that school only, so the bar carries them offline. They are held to the macOS agent's rules: a name of at most 120
characters with nothing invisible in it, text that can be read on the colour behind it (at least 4.5 to 1), and a PNG or JPEG logo of
at most 512 KiB and 2,048 by 2,048 pixels, measured from its own header before anything decodes it. Anything that breaks a rule
leaves what was kept; with nothing kept the bar is Toesig's own and says the school's branding is unavailable.

The bar is built for a student who uses Narrator or needs larger, clearer text. Its accessible name is exactly what it draws, and
Windows is told of an alert when it appears or what it says changes, once each time, so Narrator reads it without the student moving
to it. Its text is always at least 4.5 to 1 on its colour: a school's colours that are not are replaced by Toesig's own. With a
high-contrast theme on, it uses the theme's highlight colours instead of the school's, and it draws its text larger when the student
makes text larger in Windows' settings. It has nothing to press and never takes the keyboard. These are tested on the real window,
read through Windows' accessibility interface; how Narrator actually sounds is still to be heard by a person.

From the moment the agent starts, an icon in the notification area says whether the computer is supervised, so a student can check
between lessons rather than only when something appears. Each state has its own shape: a ring struck through when Toesig cannot
reach the school, an empty ring when it is connected and not in a room, a filled disc in a room. Opening it says, in plain words,
which room, what the teacher can see and what they cannot (the camera and microphone are off, or, while an exam's camera is on, that
the camera is watched too; in an exam that allows the microphone, that it turns on only while the teacher listens, and while it is on,
that the teacher can hear the room; a study room sees the schoolwork, not the rest of the screen), and who else is watching when the school names them. It is read from the agent each time, never kept: in a
room it never says nothing is watched, even while the connection is lost, since capture resumes the moment it reconnects. It does not
replace the bar.

In a room the student can message their teacher. The staff at the school who supervise the room can read what the student writes, and
a parent or guardian can ask the school for a copy; other students cannot, and the panel says so. A teacher's message opens the
conversation without taking the keyboard from whatever the student is typing in, and the teacher is told it was delivered only once
it is on the screen, never while the student has closed it or it could not be drawn. The student's own line says "sending" until the
school's server has it, and one written with no connection is kept and sent when the connection comes back. "I'm stepping away" says
plainly that the screen is still being recorded, and "Tell my teacher I've finished" is a request, never a release. A link in a
message opens in the student's browser only when they click it, and only a web link. A release takes the conversation away with the
bar, and says so when it cannot.

## How it runs

Two small programs, both running as the signed-in Windows user with no console window, and neither ever asking for
administrator rights: the agent, and a supervisor that starts it, starts it again ten seconds after it stops unexpectedly and
leaves it stopped when it stops on purpose. One of each runs in a user's session. When the user signs out or the computer shuts
down, Windows tells the agent, which stops cleanly, and the supervisor starts nothing while the session is ending. Each keeps a
small log under
`%LOCALAPPDATA%\Toesig`, held to a few megabytes, which says why it stopped.

## Installing, setting up and removing it

Installing puts Toesig in `%LOCALAPPDATA%\Programs\Toesig` for the signed-in Windows user, with no administrator prompt, and lists
it in Windows' Settings under installed apps; it does not set Toesig to start. Setup opens next: the parent enters the school's
code, reads and accepts the school's notice, sees which browsers Toesig can be added to, and sees the bar a student will see. Only
then is Toesig set to start when the user signs in, as a value under the user's own Run key, and nothing system-wide is written.

Removing Toesig from Settings asks first, then stops Toesig, removes its startup entry, its registration with the browsers, its
Settings entry, its data (the credential, the log and the school's branding) and finally its program folder, and says anything it
could not remove. Nothing else on the computer is touched. Toesig first tries to tell the school that the computer is no longer
supervised and says whether it could; if it could not, the school sees the computer stop connecting. The enrolment on the
school's side is the school's to remove.

## What is in the package

The package is one zip, one for each processor: `toesig-agent-windows-x64.zip` and `toesig-agent-windows-arm64.zip`. Each holds the
three programs (the agent, its supervisor and the browser extension's bridge) and the .NET runtime they run on, because installing for one
Windows user puts nothing where every user of the computer would find it. Everything in it is open source: Toesig's own programs, under
this repository's licence; Microsoft's .NET runtime, open source under the MIT licence with notices for what it includes from
others; and the two typefaces the setup window and the chat panel are set in, Plus Jakarta Sans and JetBrains Mono, inside Toesig's
interface library, under the SIL Open Font Licence. Those licences and notices are in the package beside the programs. No third-party installer tool builds or installs it; the
agent installs itself (`Toesig.Agent.exe install`).

The build holds each package to an exact list of its files: Toesig's own, and the runtime's, each of those named with its SHA-256 in
a list kept in this repository (`src/Toesig.Agent.Core/Update/runtime-*.txt`), and it refuses a package holding anything else. The list
is compiled into the agent's library, so when an update arrives, the agent holds the new build's runtime to the list that build's own
signed library carries.

Only the x64 package is offered for now. The Arm64 one is built on every change so that it keeps building, and is offered only once it
has run on Arm hardware.

## What Windows itself may say

Windows decides some things about any program it does not know, and the install page will say so plainly:

- **Windows in S mode** runs only programs from the Microsoft Store. Toesig is not in the Store, so it cannot run on a computer in S
  mode; leaving S mode is a free, one-way change in Windows' own settings, and it is the family's decision, never Toesig's.
- **Smart App Control**, on a new installation of Windows 11, judges a program it has not seen before and may block it, more often while
  a program is new and little used. Toesig never asks for it to be turned off.
- **Microsoft Defender SmartScreen** may warn that the program is not commonly downloaded, until enough people have run that signed
  build. A warning, or a Defender detection, on a Toesig build is treated as a finding about that build and investigated; Toesig never
  asks anyone to add an exclusion, to turn off SmartScreen or Defender or to bypass User Account Control.

If Windows warns about or blocks Toesig, leave the warning as it is and tell your child's school, which tells us.

## What it keeps

When a parent completes setup, the school's server gives the agent a secret of its own, its device credential. The agent keeps
it encrypted with Windows' data protection (DPAPI) for the signed-in user, in `%LOCALAPPDATA%\Toesig\credential`, which
uninstalling removes, and never writes the secret itself to any file. It is kept for the server and relay it was enrolled with,
and an agent whose configuration is changed afterwards to name another sends it nowhere. To tell the school's server which
computer it is, the agent sends the computer's name and an identifier made from Windows' own for this installation of Windows
and the school's id: the same every time for that school, unrelated for any other school and never Windows' identifier itself.
When setup is not given the school's id (the enrolment code decides the school, and the server names it only in its answer, after
the identifier is sent), the identifier is made from Windows' own and the school's server's address instead: the same every time for
that server and unrelated for any other server, but the same for every school that server serves. Enrolment sends them, and the
credential goes only to the relay and the server it was kept for.

## Code signing policy

Releases are not signed yet. Until they are, every release on the
[releases page](https://github.com/toesighq/toesig-agent-windows/releases) is unsigned, is marked as a pre-release and is not for
families to install.

Every release is built by GitHub Actions on GitHub's own runners, from a version tag on a commit in this repository that CI has
passed ([the release workflow](.github/workflows/release.yml)). The workflow only makes a draft; a person publishes it.

- **Committers:** the maintainers, the members of the [toesighq organisation](https://github.com/orgs/toesighq/people). Today
  that is one person, the project's owner.
- **Reviewers:** the same maintainers. Every change from anyone else is reviewed by a maintainer before it is merged.
- **Approvers:** the owners of the [toesighq organisation](https://github.com/orgs/toesighq/people). Each release is approved
  and published by hand, and only for a build GitHub Actions made from this repository; once releases are signed, each signing
  is approved the same way.

Everyone in these roles uses two-factor authentication on GitHub.

**Privacy:** this program sends what it collects only to the school's Toesig server it was set up with.
[PRIVACY.md](PRIVACY.md) says what it collects and when, the two things that can reach another address and what it never does.

## Building

You need Windows and the .NET SDK named in [`global.json`](global.json) (10.0).

```powershell
dotnet build Toesig.Agent.slnx
```

Every analyser warning is an error, and CI also checks formatting with
`dotnet format Toesig.Agent.slnx --verify-no-changes`. The tests are a console program with a harness of their own:

```powershell
dotnet run --project tests/Toesig.Agent.Tests
```

The agent takes no third-party package. The only packages the build fetches are Microsoft's own .NET runtime packs and program
hosts for each processor; a package carries only the runtime its programs use, held to the list above. To build the package and check
what is in it:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/package.ps1 -Rid win-x64 -Out <folder> -Tier FAMILY -Version 1.2.3
```

After the SDK in `global.json` moves to a newer .NET, the runtime changes, and the build refuses the package until the runtime list is
written again (`-WriteRuntimeList`) and that change is committed.

## Reporting a security problem

Please do not open a public issue. See [SECURITY.md](SECURITY.md).

## Contributing

Please open an issue before a pull request. Every change from outside the maintainers is reviewed by one of them before it is
merged.

## Licence

[Apache License 2.0](LICENSE). The licence gives no right to use the Toesig name or logo (section 6).
