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

Windows' encoder takes only 44.1 or 48 kHz, at 96 kbps and more: the protocol's format cannot be made with it. Windows 11: not yet run.
