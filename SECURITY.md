# Reporting a security problem

**Please do not report a security problem in a public issue, a pull request or a discussion.**

Report it privately through GitHub: open the **Security** tab of this repository and choose **Report a vulnerability**.
Only the maintainers can read what you send. If that button is not there, open an issue titled "Security contact" with no
details in it, and a maintainer will give you a private way to send the report.

Say what you found, how to reproduce it and what you think it allows. If it concerns the Toesig server or another part of
Toesig rather than this agent, report it the same way and it will reach the right place.

We aim to acknowledge a report within seven days and to keep you told what happens to it. There is no bug bounty.

## What matters most

This program runs on children's home computers. The reports we most want to hear about are anything that lets the agent:

- capture a screen, a camera or a microphone outside a room a teacher admitted the student to;
- run with more rights than the Windows user it was installed for;
- be impersonated, or accept a server that is not the school's;
- leave anything behind after it is uninstalled.

## Supported versions

Only the latest release is supported. Releases are unsigned until code signing is in place (see the code signing policy in
the README), and the agent installs only a signed update, so until then a fix reaches a computer only when the new release
is installed by hand. Once releases are signed, fixes reach installed computers through the agent's own updater.
