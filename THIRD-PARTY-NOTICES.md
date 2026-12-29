# Third-party notices

Brain Scan is MIT licensed (see [LICENSE](LICENSE)). The files below come from other projects and keep their own licenses.

## VT323 font

- Files: `terminal-profile/fonts/VT323-Regular.ttf`, license text in `terminal-profile/fonts/OFL.txt`
- Version: **2.000**
- Copyright 2011, The VT323 Project Authors (peter.hull@oikoi.com)
- License: SIL Open Font License, Version 1.1 (<https://openfontlicense.org>)
- Source: <https://github.com/google/fonts/tree/main/ofl/vt323> (Google Fonts)

The font is bundled unmodified so the optional Windows Terminal profile can use it. The OFL allows using, copying and
redistributing the font with software; it may not be sold on its own, and the license text must stay with it. The font is
not part of the `brainscan` program: the program never loads it, and the terminal draws the text.

## .NET 8 Runtime

- Files: linked into the self-contained `brainscan` program (`win-x64\brainscan.exe` and `linux-x64\brainscan`)
- Version: **8.0.34** (Windows x64 and Linux x64)
- Copyright (c) .NET Foundation and Contributors
- License: MIT License (<https://github.com/dotnet/runtime/blob/main/LICENSE.TXT>)
- Source: <https://github.com/dotnet/runtime>

Self-contained builds bundle the .NET 8 runtime so `brainscan` runs without a separate runtime install. The runtime stays under its own MIT license.

```text
The MIT License (MIT)

Copyright (c) .NET Foundation and Contributors

All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Brain-Scan.ico

This icon is original Brain Scan artwork. It is not a third-party work.

- Files: `Brain-Scan.ico` beside `brainscan.exe`, `terminal-profile/icon/Brain-Scan.ico`, and the icon embedded in `win-x64\brainscan.exe`
- Version: the icon has no separate version number; it has shipped unchanged since Brain Scan 0.2.1
- Origin: created for rekt.tools in December 2026 as the Brain Scan "Scan Frame" icon. The larger sizes were rendered from the project's SVG (`assets/icon/svg/brain-scan-icon_A2_scan-frame-anatomical.svg`); the 16, 24 and 32 pixel sizes are pixel art drawn for the same icon
- License: distributed with Brain Scan. No separate license is assigned to the icon.
