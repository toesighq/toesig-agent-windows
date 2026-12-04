# The typefaces

The setup window and the chat panel are set in the two typefaces Toesig's website uses. The files here are the same files the macOS
agent ships, and those are the upstream variable fonts with nothing changed but their names (the `[wght]` in the upstream names is
dropped, since a shell reads it as a pattern).

| File                           | What it is                                      | Where it comes from                                                                                                   |
| ------------------------------ | ----------------------------------------------- | --------------------------------------------------------------------------------------------------------------------- |
| `PlusJakartaSans-Variable.ttf` | Plus Jakarta Sans 2.7.1, variable (`wght` axis) | `variable/PlusJakartaSans[wght].ttf` in the 2.7.1 release of [tokotype/PlusJakartaSans](https://github.com/tokotype/PlusJakartaSans) |
| `JetBrainsMono-Variable.ttf`   | JetBrains Mono 2.304, variable (`wght` axis)    | `fonts/variable/JetBrainsMono[wght].ttf` in the v2.304 release of [JetBrains/JetBrainsMono](https://github.com/JetBrains/JetBrainsMono) |
| `OFL-Plus-Jakarta-Sans.txt`    | Plus Jakarta Sans's licence                     | `OFL.txt` in the same release                                                                                         |
| `OFL-JetBrains-Mono.txt`       | JetBrains Mono's licence                        | `OFL.txt` in the same release                                                                                         |

Both are under the SIL Open Font Licence 1.1, whose text is beside each file.

All four are embedded in `Toesig.Agent.Surfaces.dll`. The fonts are never loose files in the package; the two licences also stand beside
the programs there, as text files, so every copy of the package carries them. Each font's SHA-256 is compiled into the program
(`Typefaces.cs`) and checked before Windows is asked to read it, from the very bytes checked, and the tests hold this folder to the same
digests:

```
3c9102733d96af218ea12aab89fd2c04a6d3c2bee9acf37057fc9b29139b451b  PlusJakartaSans-Variable.ttf
662a196d58f1183bf2d77428b6d5283fe3f45161ab021bea4036bc98e5cac016  JetBrainsMono-Variable.ttf
995c7199cab65954f545996326755daee7b63cc6b42b06c13da1f9502ab08a99  OFL-Plus-Jakarta-Sans.txt
30f0c136e3c88e422d0791acd97238870f9054a9729bc34cf2ff0d4ed8cac4ad  OFL-JetBrains-Mono.txt
```

A face that cannot be loaded is drawn in Windows' own instead: Segoe UI for Plus Jakarta Sans and Consolas for JetBrains Mono. The
indicator, the banner and the notification-area icon never use these files.
