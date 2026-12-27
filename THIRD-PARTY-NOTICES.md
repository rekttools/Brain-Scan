# Third-party notices

Brain Scan is MIT licensed (see [LICENSE](LICENSE)). The files below come from other projects and keep their own licenses.

## VT323 font

- Files: `terminal-profile/fonts/VT323-Regular.ttf`, license text in `terminal-profile/fonts/OFL.txt`
- Copyright 2011, The VT323 Project Authors (peter.hull@oikoi.com)
- License: SIL Open Font License, Version 1.1 (<https://openfontlicense.org>)
- Source: <https://github.com/google/fonts/tree/main/ofl/vt323> (Google Fonts)

The font is bundled unmodified so the optional Windows Terminal profile can use it. The OFL allows using, copying and
redistributing the font with software; it may not be sold on its own, and the license text must stay with it. The font is
not part of the `brainscan` program: the program never loads it, and the terminal draws the text.

## .NET 8 Runtime

- Files: linked into the self-contained `brainscan` program (`win-x64\brainscan.exe` and `linux-x64\brainscan`)
- Copyright Microsoft Corporation
- License: MIT License (<https://github.com/dotnet/runtime/blob/main/LICENSE.TXT>)
- Source: <https://github.com/dotnet/runtime>

Self-contained builds bundle the .NET 8 runtime so `brainscan` runs without a separate runtime install. The runtime stays under its own MIT license.
