# Privacy policy: Toesig Agent for Windows

Effective 28 December 2026. Published by Toesig (Pty) Ltd, a company registered in South Africa (2026/959034/07), Cape Town.

This policy covers the program in this repository, the Toesig Agent for Windows: the small program a family installs on their
child's Windows computer so that the child's school can supervise study at home. It is written from what the program's code
does, and it changes when the code does; every change to it is in this repository's history. The [README](README.md) says the
same things in more detail.

## Who is responsible

The school decides whether and how its students are supervised, which teachers can see what and how long anything is kept. It
is the responsible party for its students' personal information under the Protection of Personal Information Act (POPIA), and
it tells families what it does in the notice a parent reads during setup. Until a parent has read and accepted that notice, the
program sends only what setup needs to enrol the computer (listed below), and nothing is captured.

## Where it sends what it collects

To the school's Toesig server, over an encrypted connection whose certificate the program checks against keys pinned at setup. It
sends nothing to advertisers or analytics services, and it contains no advertising or analytics code.

Whoever installs the program for the school may give setup the server's address. Otherwise setup finds it from the code, which
carries the school's short name in front: before the computer is enrolled, it asks that name's own address under `toesig.co.za` for
the school's card, and sends neither the code nor anything about the computer until the card is shown to be Toesig's and the server
has proved that it holds the key the card names. Asking for the card shows the server the computer's public IP address, as any
connection does.

Two things can reach another address:

- **Updates.** Now and then the program asks the school's server for the latest release. When there is a newer one, it downloads
  it from the https address the server names, which may be another site, and installs it only if its SHA-256 is the one the
  server named, Toesig's own programs and libraries in it are signed as a Toesig release and every other file in it is on a list that
  Toesig's signed library carries. Until releases are signed, it installs no update. The site
  the package comes from sees the computer's public IP address, as with any download.
- **A network check.** During a room, the school's server may ask Toesig's browser extension to open an address the server
  names, to see whether the browser's traffic leaves the computer the same way the program's does (a VPN can make them differ).
  The site at that address sees the computer's public IP address, as with any page the browser opens.

## What it collects, and when

**When a parent sets it up**, once, before the notice is shown:

- the code from the school;
- the computer's name, and an identifier made from Windows' own identifier for this installation of Windows and the school's
  id: the same every time for that school, unrelated for any other school and never Windows' identifier itself. When setup is not
  given the school's id, which it need not be since the code decides the school, the identifier is made from Windows' own identifier
  and the address of the school's server instead: the same every time for that server and unrelated for any other server, but the
  same for every school that server serves;
- the program's version, and that it runs on Windows.

**When the parent accepts the school's notice:** the name the parent types, their relationship to the student and the version of
the notice they accepted.

**While it runs**, whether or not the student is in a room:

- a heartbeat every few seconds, so the school can see that the computer is connected;
- with its first message on each connection: its identifiers, the program's version, the room or exam it holds if any, whether
  this computer's screen can be captured, how it was installed and what it found when it checked its own files' signature;
- now and then, a request to the school's server for the school's name, colours and logo, and for the latest release;
- when the school's server asks, before an admission or during a room: whether a VPN from Toesig's own list is in use, as a
  network adapter carrying traffic or a running program (this Windows version gives the browser extension no list of VPN extensions
  to look for), and whether a virtual machine or a remote desktop session is,
  never naming the family's other programs, extensions or network adapters;
- when the school asks: each browser that has a window open, and whether Toesig's browser extension is in it.

**Only while a teacher has admitted the student to a room**, never before the admission and never after the release:

- pictures of the screen: at most one every two seconds for each display (one a second while a teacher is looking at it
  closely), sent only when the screen has changed or at least every thirty seconds, at the width the school's server asks for
  (800 pixels, or 1,600 while a teacher is looking closely, unless it names another) and never wider than the display, for up to
  four displays. In a study room only the study browsers' windows are captured, and the rest of the screen is black;
- enhanced screen view, live video of the main display: started by the school's server only in an assessment room and only while
  a teacher has it open, stopped by the program after ten and a half minutes at most and announced by the bar on the screen
  while it runs;
- a video of the main display, only in an assessment room and only when a teacher flags a moment. While the student is in the room
  the program keeps up to the last five minutes of that display in this computer's memory, when the school's server asks for it, and
  goes on throwing the oldest away; after a flag it also holds what it has not yet managed to send, up to a
  fixed limit, with the part whose turn is next copied out to be sent. When a teacher flags, it sends what it holds and what comes after, until the
  teacher stops, the student is released or an hour has passed. If nobody flags, none of it is sent. Nothing is added while the screen is locked or
  the bar on the screen is not there, though what was on the screen before a lock may still be on its way to the school
  after it. All of it is let go of when the student is released, when consent is withdrawn and when the program ends. The student is
  not told at the moment of a flag;
- the applications in the taskbar, with their window titles only in a room whose settings collect titles, such as an assessment.
  In any other room the titles are read on the computer and dropped there before anything is sent, and an app known only by its
  window's title, as a Microsoft Store app can be when minimised, is listed without it;
- from Toesig's browser extension: a blocked request, a visit to an AI site and the open tabs, with the address and title only
  where the room collects titles and otherwise only the site's domain;
- the chat between the student and their teacher, and the student's "I'm stepping away" and "I've finished";
- the name of an application the room's block list closed;
- how many displays the computer has and their size, and a short technical reason when something could not be done as the room
  asked, such as a picture, enhanced screen view or the room's rules.

**Only in an exam a teacher has started**, after the student has been asked, and with a notice on the screen for the whole of the exam:

- pictures from the camera, if the student allowed it;
- sound from the microphone, if the student allowed it, and only while a teacher has pressed Listen for that student. It is what the
  room sounds like: other people in it, and conversations elsewhere in the home, can be heard. The microphone is opened when the
  teacher starts to listen and closed when they stop, when the connection is lost and when the exam or the room ends. Nothing is sent
  while the screen is locked. Windows shows a microphone of its own beside the clock while it is open. Neither the camera nor the
  microphone is ever opened on the school's server's word alone: only on the student's own answer, given on this computer for that
  exam. When the program starts again inside an exam and that answer is gone, the student is asked again, unless the school's server
  already holds a no, which is kept to. The school's server
  holds the last five minutes of an exam in its memory, sound included, and keeps them as a recording only if the teacher flags a
  moment.

## What it never does

- It never captures anything outside a room a teacher admitted the student to, and it never watches another Windows user's
  account on the same computer.
- It never writes a picture of the screen or the camera to the computer's disk. The minutes of the screen that it holds in an
  assessment room are in memory that it asks Windows never to write to the page file, and it keeps none where Windows refuses. Two
  things are outside that memory: single pictures while they are made, the newest one until the next replaces it, and, after a flag, the
  part of the video that waits to be sent. They are in ordinary memory and the graphics card's, which Windows may move to its page
  file when the computer runs short of memory. **Hibernation is the exception**: when the
  computer hibernates, Windows itself writes all of its memory to the drive, whatever any program does, and only the
  drive's own encryption protects that.
- It asks Windows to make no report and no copy of its memory if it crashes, so that a crash leaves no picture behind. A debugging tool
  that somebody has set up on the computer themselves is outside its reach.
- It never records sound on the computer, never works out what was said and never opens the microphone outside an exam, or in one
  while nobody listens.
- It never records keystrokes or opens the student's files.
- It never locks the computer or takes it away from the child. The only thing it closes is an application the school's block
  list names, during a room, and it asks that application to close as its own close button would.

## What it keeps on the computer

All of it for the signed-in Windows user only, in that user's own folders and settings:

- Its programs, and the settings for the school: the server's address and the keys it checks the server's certificate against.
- Its device credential, encrypted with Windows' data protection (DPAPI) for the signed-in user.
- The school's name, colours and logo, so that the bar on the screen can show them offline.
- A small log, held to a few megabytes, which says what the program did, such as when it connected and the name of any
  application a block list closed, and why it stopped. It holds no pictures of the screen and no chat messages.
- In an exam, the student's own answer about the camera and the microphone, with the exam's number and the time, so that a program
  that starts again in the middle of that exam does not ask again and a no stays a no. It is deleted when the exam or the room ends;
  one left behind, by a computer switched off for example, counts for nothing after a day and is deleted when the program next starts.
- Four small records of its own: an update that failed, so it is not tried again at once; whether this computer's graphics
  hardware can make live video and Windows can make sound for a teacher; and, while the screen is being held in an assessment room,
  that it is, with the program's version, so that a graphics driver that crashes the program is not asked again. After such a crash that
  one stays until a later recording ends as it should, which this version does not make. After ends that nobody can explain it stays, with
  their number and the time, until a recording ends as it should or the program starts a day or more later. None of them holds anything that was on the screen. While an update is being checked, its download too, removed
  when the check ends; one a shutdown or a sign-out interrupts stays in the user's temporary folder (`%TEMP%\toesig-updates`), which
  nothing removes yet.
- In Windows' settings for that user: the entry that starts it at sign-in, its entry in Settings > Apps and its registration with
  the browsers Toesig supports, so that Toesig's browser extension can reach it: one entry under each of Chrome's, Chromium's, Edge's
  and Mozilla's settings, each naming a small file in Toesig's own folder. These are written whether or not those browsers are
  installed, so that a browser installed later can reach it too.

Uninstalling removes all of it with the program, but for such a download, and says if anything could not be removed.

## How long the school keeps things

What the school's Toesig server keeps, such as footage a teacher has chosen to preserve and the record of what happened in a
room, it keeps for the periods the school sets, and then deletes automatically. Every time someone opens a student's screen or
camera, or listens, that is recorded for the school's administrators to see.

## The choices a family has

- **Seeing it.** Whenever the screen is being captured, a bar at the top of the screen says so: it is on the screen before capture
  starts and put back within a second when another program closes, hides or moves it, though a full-screen program or a window kept
  above it can cover it. An icon in the notification
  area says at any time whether the computer is supervised.
- **The camera and the microphone.** Each is used only in an exam, after the student has been asked (and again without asking if the
  program starts again during that exam), and only if Windows' own privacy settings allow it. The student can say no, and turning either off in Windows' settings refuses it too. The program never changes those settings.
- **Withdrawing consent.** A parent can withdraw consent through the school. The program then stops, says so on the screen and
  no longer starts when the student signs in. If Windows will not let it remove its own startup entry, it may start again but
  watches nothing, and the notice on the screen says how to remove it.
- **Removing it.** It can be uninstalled from Windows' Settings > Apps at any time, with no administrator rights. It tries to tell
  the school that the computer is no longer supervised, and says whether it could; if it could not, the school sees the computer
  stop connecting.

## Children

The program runs on children's computers. It is installed by a parent, who reads and accepts the school's notice first, and the
school decides how it is used.

## Questions

Questions about what a school collects, sees or keeps, or about a student's information, go to the school first: the school's
notice governs them. Questions about this program or this policy can be sent to Toesig (Pty) Ltd through
https://www.toesig.co.za. To report a security problem, see [SECURITY.md](SECURITY.md).

## Changes

A change to this policy is made in this repository, where its history can be read, and the effective date above changes with
it.
