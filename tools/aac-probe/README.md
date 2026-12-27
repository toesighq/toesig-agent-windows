# AAC probe

Asks Windows' own AAC encoder (the Media Foundation transform) to take the protocol's audio format, AAC-LC, mono, 16 kHz, 24 kbps, in
ADTS frames, and a few others beside it, and says which it accepts. It is the check W35-S11-AC6 asks for before any audio code, and is
run by hand on each version of Windows, never by CI (a Windows Server runner has no Media Foundation).

Run it from this folder with `dotnet run`. It opens no microphone and records nothing.

## Results

Windows 10, version 22H2 (build 19045), 2026-12-04:

| Format, AAC-LC in ADTS frames | Accepted |
| ----------------------------- | -------- |
| 16 kHz mono 24 kbps (the protocol's) | no |
| 16 kHz mono 96 kbps | no |
| 44.1 kHz mono 24 kbps | no |
| 44.1 kHz mono 96 kbps | yes |
| 48 kHz mono 24 kbps | no |
| 48 kHz mono 96 kbps | yes |
| 48 kHz mono 128 kbps | yes |

Windows 11 Enterprise, version 25H2 (build 26200), **on an Arm processor**, 2026-12-27: the same seven answers. Asked by the workflow
`.github/workflows/windows-11-sound.yml` (run 52077452896), which somebody starts by hand, on GitHub's own Windows 11 computer.

Windows' encoder takes only 44.1 or 48 kHz, at 96 kbps and more: the protocol's first format, 16 kHz at 24 kbps, cannot be made with it, and
the agent sends the protocol's other one, 48 kHz at 96 kbps. Not yet asked: a Windows 11 on an Intel or AMD processor and an edition without
Microsoft's media features. Nothing rests on a guess about either, because the agent asks each computer's own encoder when it starts, and
where the answer is no it says that nobody can listen there.
