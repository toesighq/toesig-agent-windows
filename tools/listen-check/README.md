# Listen check

Tries the agent's own microphone and sound encoder (`WasapiMicrophone`, `MediaFoundationAac`) on one computer, by hand, and prints
counts. CI never runs it with a microphone. It names no device, keeps no sound and writes none to a disk.

| Run from this folder | What it does |
| -------------------- | ------------ |
| `dotnet run` | says whether Windows' encoder makes the protocol's format and how many microphones Windows lists as active. Opens nothing. Ends with 0 when the encoder does and 1 when it does not |
| `dotnet run -- --tone <file>` | writes four chunks of twelve frames of a tone the program makes itself, through the same encoder. This is the one thing it ever writes, and the tests' fixture was made with it. Opens nothing |
| `dotnet run -- --real` | **opens the microphone for three seconds** while a very quiet tone plays, then prints how many samples came, whether they were silence, how many frames they made, how long closing took and whether the tone got quieter |
| `dotnet run -- --real --control` | the same, and then opens the microphone once more the way a voice call does, which Windows answers by turning other programs down. It shows that the measurement would have noticed |

The tone is played by a second copy of the program, because Windows never turns a program down for its own microphone.

## Results

Windows 10, version 22H2 (build 19045), x64, 2026-12-27:

| Question | Answer |
| -------- | ------ |
| Does Windows' encoder make AAC-LC, mono, 48 kHz, 96 kbps in ADTS frames | yes, each frame 199 to 525 bytes for the first tone tried, 213 to 255 for the fixture's |
| From opening to open | 68 and 86 ms |
| Three seconds of sound | 144,000 and 148,800 samples, not silence, 138 and 143 whole frames |
| From closing to closed | 5 ms, both times |
| The tone before, during and after | -48.0 dB each time: nothing was turned down |
| The tone while the microphone was opened as a call | -66.0 dB |

Windows 11 Enterprise, version 25H2 (build 26200), on an Arm processor, 2026-12-27 (the workflow `windows-11-sound.yml`, run
52077452896; that computer has no microphone, so only the encoder was asked):

| Question | Answer |
| -------- | ------ |
| Does Windows' encoder make AAC-LC, mono, 48 kHz, 96 kbps in ADTS frames | yes, and its frames of the tone (241 to 306 bytes) were taken by the server's own reader as well as by the agent's |
| Opening, sound, closing and whether anything gets quieter | not asked: no microphone there |
