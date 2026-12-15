namespace RektTools.Banner;

/// <summary>How much color the terminal can show.</summary>
public enum BannerColor { TrueColor, Ansi256, Mono }

/// <summary>
/// The rekt.tools CLI banner: the pixel skull on the left, then a two-line wordmark in one pixel font:
/// the tool name on top (white) and "rekt.tools" under it ("rekt" white, "." red, "tools" green),
/// then a plain version line. Any rekt.tools CLI can call <see cref="Render"/> with its own name.
/// Pixels are drawn with half blocks, two pixel rows per text row.
/// </summary>
public static class RektBanner
{
    public const string White = "FFFFFF", Green = "00E83A", Red = "FF3030", Ink = "0B0E14";

    /// <summary>Skull art. W white, G green, R red (candle), X red eye, k dark eye, . empty. 17 x 28 pixels.</summary>
    private static readonly string[] Skull =
    {
        ".......GGG.......",
        ".......GGG.......",
        ".......GGG.......",
        ".......GGG.......",
        ".......GGG.......",
        "..WWWWWWWWWWWWW..",
        ".WWWWWWWWWWWWWWW.",
        "WWWWWWWWWWWWWWWWW",
        "WWWWWWWWWWWWWWWWW",
        "WWWXWWWXWWkkWWWWW",
        "WWWXXWXXWWWkkWWWW",
        "WWWWXXXWWWWWkkWWW",
        "WWWXXWXXWWWkkWWWW",
        "WWWXWWWXWWkkWWWWW",
        "WWWWWWWWWWWWWWWWW",
        "WWWWWWWWWWWWWWWWW",
        "WWWWWWWWWWWWWWWWW",
        ".WWWWWWWWWWWWWWW.",
        "...WWWWWWWWWWW...",
        "...WWWWWWWWWWW...",
        "...WWWWWWWkWWW...",
        "...WWWWWWWkWWW...",
        "....WWWWWWkWW....",
        ".......RRR.......",
        ".......RRR.......",
        ".......RRR.......",
        ".......RRR.......",
        ".......RRR.......",
    };

    /// <summary>Lowercase pixel font. 12 rows per glyph: 3 ascender, 7 x-height, 2 descender.</summary>
    private static readonly Dictionary<char, string[]> Font = new()
    {
        ['a'] = new[]
        {
            ".....",
            ".....",
            ".....",
            ".WWW.",
            "...WW",
            ".WWWW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".WWWW",
            ".....",
            ".....",
        },
        ['b'] = new[]
        {
            "WW...",
            "WW...",
            "WW...",
            "WWWW.",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WWWW.",
            ".....",
            ".....",
        },
        ['c'] = new[]
        {
            ".....",
            ".....",
            ".....",
            ".WWWW",
            "WW...",
            "WW...",
            "WW...",
            "WW...",
            "WW...",
            ".WWWW",
            ".....",
            ".....",
        },
        ['d'] = new[]
        {
            "...WW",
            "...WW",
            "...WW",
            ".WWWW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".WWWW",
            ".....",
            ".....",
        },
        ['e'] = new[]
        {
            ".....",
            ".....",
            ".....",
            ".WWW.",
            "WW.WW",
            "WW.WW",
            "WWWWW",
            "WW...",
            "WW...",
            ".WWWW",
            ".....",
            ".....",
        },
        ['f'] = new[]
        {
            "..WWW",
            ".WW..",
            ".WW..",
            "WWWW.",
            ".WW..",
            ".WW..",
            ".WW..",
            ".WW..",
            ".WW..",
            ".WW..",
            ".....",
            ".....",
        },
        ['g'] = new[]
        {
            ".....",
            ".....",
            ".....",
            ".WWWW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".WWWW",
            "...WW",
            "WWWW.",
        },
        ['h'] = new[]
        {
            "WW...",
            "WW...",
            "WW...",
            "WWWW.",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".....",
            ".....",
        },
        ['i'] = new[]
        {
            "..",
            "WW",
            "..",
            "WW",
            "WW",
            "WW",
            "WW",
            "WW",
            "WW",
            "WW",
            "..",
            "..",
        },
        ['j'] = new[]
        {
            "....",
            "..WW",
            "....",
            "..WW",
            "..WW",
            "..WW",
            "..WW",
            "..WW",
            "..WW",
            "..WW",
            "..WW",
            "WWW.",
        },
        ['k'] = new[]
        {
            "WW...",
            "WW...",
            "WW...",
            "WW..W",
            "WW.WW",
            "WWWW.",
            "WWW..",
            "WWWW.",
            "WW.WW",
            "WW..W",
            ".....",
            ".....",
        },
        ['l'] = new[]
        {
            "WW.",
            "WW.",
            "WW.",
            "WW.",
            "WW.",
            "WW.",
            "WW.",
            "WW.",
            "WW.",
            ".WW",
            "...",
            "...",
        },
        ['m'] = new[]
        {
            "........",
            "........",
            "........",
            "WWWWWWW.",
            "WW.WW.WW",
            "WW.WW.WW",
            "WW.WW.WW",
            "WW.WW.WW",
            "WW.WW.WW",
            "WW.WW.WW",
            "........",
            "........",
        },
        ['n'] = new[]
        {
            ".....",
            ".....",
            ".....",
            "WWWW.",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".....",
            ".....",
        },
        ['o'] = new[]
        {
            ".....",
            ".....",
            ".....",
            ".WWW.",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".WWW.",
            ".....",
            ".....",
        },
        ['p'] = new[]
        {
            ".....",
            ".....",
            ".....",
            "WWWW.",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WWWW.",
            "WW...",
            "WW...",
        },
        ['q'] = new[]
        {
            ".....",
            ".....",
            ".....",
            ".WWWW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".WWWW",
            "...WW",
            "...WW",
        },
        ['r'] = new[]
        {
            ".....",
            ".....",
            ".....",
            "WW.WW",
            "WWWWW",
            "WWW..",
            "WW...",
            "WW...",
            "WW...",
            "WW...",
            ".....",
            ".....",
        },
        ['s'] = new[]
        {
            ".....",
            ".....",
            ".....",
            ".WWWW",
            "WW...",
            "WW...",
            ".WWW.",
            "...WW",
            "...WW",
            "WWWW.",
            ".....",
            ".....",
        },
        ['t'] = new[]
        {
            "....",
            ".WW.",
            ".WW.",
            "WWWW",
            ".WW.",
            ".WW.",
            ".WW.",
            ".WW.",
            ".WW.",
            "..WW",
            "....",
            "....",
        },
        ['u'] = new[]
        {
            ".....",
            ".....",
            ".....",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".WWWW",
            ".....",
            ".....",
        },
        ['v'] = new[]
        {
            ".....",
            ".....",
            ".....",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".WWW.",
            "..W..",
            ".....",
            ".....",
        },
        ['w'] = new[]
        {
            "........",
            "........",
            "........",
            "WW.WW.WW",
            "WW.WW.WW",
            "WW.WW.WW",
            "WW.WW.WW",
            "WW.WW.WW",
            "WW.WW.WW",
            ".WWWWWW.",
            "........",
            "........",
        },
        ['x'] = new[]
        {
            ".....",
            ".....",
            ".....",
            "WW.WW",
            "WW.WW",
            ".WWW.",
            "..W..",
            ".WWW.",
            "WW.WW",
            "WW.WW",
            ".....",
            ".....",
        },
        ['y'] = new[]
        {
            ".....",
            ".....",
            ".....",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".WWWW",
            "...WW",
            "WWWW.",
        },
        ['z'] = new[]
        {
            ".....",
            ".....",
            ".....",
            "WWWWW",
            "...WW",
            "..WW.",
            ".WW..",
            "WW...",
            "WW...",
            "WWWWW",
            ".....",
            ".....",
        },
        ['0'] = new[]
        {
            ".WWW.",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".WWW.",
            ".....",
            ".....",
        },
        ['1'] = new[]
        {
            ".WW..",
            "WWW..",
            ".WW..",
            ".WW..",
            ".WW..",
            ".WW..",
            ".WW..",
            ".WW..",
            ".WW..",
            "WWWW.",
            ".....",
            ".....",
        },
        ['2'] = new[]
        {
            ".WWW.",
            "WW.WW",
            "...WW",
            "...WW",
            "..WW.",
            ".WW..",
            "WW...",
            "WW...",
            "WW...",
            "WWWWW",
            ".....",
            ".....",
        },
        ['3'] = new[]
        {
            "WWWW.",
            "...WW",
            "...WW",
            "...WW",
            ".WWW.",
            "...WW",
            "...WW",
            "...WW",
            "...WW",
            "WWWW.",
            ".....",
            ".....",
        },
        ['4'] = new[]
        {
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WWWWW",
            "...WW",
            "...WW",
            "...WW",
            "...WW",
            "...WW",
            ".....",
            ".....",
        },
        ['5'] = new[]
        {
            "WWWWW",
            "WW...",
            "WW...",
            "WW...",
            "WWWW.",
            "...WW",
            "...WW",
            "...WW",
            "...WW",
            "WWWW.",
            ".....",
            ".....",
        },
        ['6'] = new[]
        {
            ".WWWW",
            "WW...",
            "WW...",
            "WW...",
            "WWWW.",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".WWW.",
            ".....",
            ".....",
        },
        ['7'] = new[]
        {
            "WWWWW",
            "...WW",
            "...WW",
            "..WW.",
            "..WW.",
            ".WW..",
            ".WW..",
            ".WW..",
            ".WW..",
            ".WW..",
            ".....",
            ".....",
        },
        ['8'] = new[]
        {
            ".WWW.",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".WWW.",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".WWW.",
            ".....",
            ".....",
        },
        ['9'] = new[]
        {
            ".WWW.",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            "WW.WW",
            ".WWWW",
            "...WW",
            "...WW",
            "...WW",
            "WWWW.",
            ".....",
            ".....",
        },
        ['.'] = new[]
        {
            "..",
            "..",
            "..",
            "..",
            "..",
            "..",
            "..",
            "..",
            "WW",
            "WW",
            "..",
            "..",
        },
        ['-'] = new[]
        {
            "....",
            "....",
            "....",
            "....",
            "....",
            "....",
            "WWWW",
            "....",
            "....",
            "....",
            "....",
            "....",
        },
        [' '] = new[]
        {
            "...",
            "...",
            "...",
            "...",
            "...",
            "...",
            "...",
            "...",
            "...",
            "...",
            "...",
            "...",
        },
    };

    private const int SkullWidth = 17, SkullHeight = 28, Gap = 3, LineGap = 2;

    /// <summary>Characters the font can draw. Others render as a space.</summary>
    public static IReadOnlyCollection<char> Supported => Font.Keys;

    /// <summary>Builds the banner text. <paramref name="toolName"/> is lowercased; "rekt.tools" is always the second line.</summary>
    public static string Render(string toolName, string? versionLine, BannerColor color)
    {
        var top = Text(toolName.ToLowerInvariant(), _ => White);
        var bottom = Text("rekt.tools", i => i < 4 ? White : i == 4 ? Red : Green);
        bool desc = HasDescender(toolName.ToLowerInvariant());
        int box = desc ? 12 : 10;
        int textHeight = box * 2 + LineGap;
        int height = Math.Max(SkullHeight, textHeight);
        if (height % 2 == 1) height++;
        int textWidth = Math.Max(top.Width, bottom.Width);
        int width = SkullWidth + Gap + textWidth;
        var px = new string?[height, width];
        var mono = new bool[height, width];

        for (int y = 0; y < SkullHeight; y++)
            for (int x = 0; x < SkullWidth; x++)
            {
                char c = Skull[y][x];
                (px[y, x], mono[y, x]) = c switch
                {
                    'W' => (White, true), 'G' => (Green, true), 'R' => (Red, true),
                    'X' => (Red, false), 'k' => (Ink, false), _ => ((string?)null, false),
                };
            }
        int y0 = (height - textHeight) / 2;
        Blit(px, mono, top, SkullWidth + Gap, y0, box);
        Blit(px, mono, bottom, SkullWidth + Gap, y0 + box + LineGap, box);

        var sb = new System.Text.StringBuilder();
        for (int y = 0; y < height; y += 2)
        {
            var line = new System.Text.StringBuilder();
            for (int x = 0; x < width; x++)
            {
                string? a = px[y, x], b = px[y + 1, x];
                if (color == BannerColor.Mono)
                {
                    bool ta = mono[y, x], tb = mono[y + 1, x];
                    line.Append(ta && tb ? '\u2588' : ta ? '\u2580' : tb ? '\u2584' : ' ');
                    continue;
                }
                if (a is null && b is null) { line.Append(' '); continue; }
                if (a == b) { line.Append(Fg(a!, color)).Append('\u2588').Append(Reset); continue; }
                if (b is null) { line.Append(Fg(a!, color)).Append('\u2580').Append(Reset); continue; }
                if (a is null) { line.Append(Fg(b, color)).Append('\u2584').Append(Reset); continue; }
                line.Append(Fg(a, color)).Append(Bg(b, color)).Append('\u2580').Append(Reset);
            }
            sb.Append(line.ToString().TrimEnd()).Append('\n');
        }
        if (!string.IsNullOrEmpty(versionLine)) sb.Append(versionLine).Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// Decides whether to show the banner and with what color. Null means don't show it:
    /// output is piped or redirected, or the program is writing machine output (JSON, quiet).
    /// NO_COLOR (any value) or TERM=dumb gives the mono banner.
    /// </summary>
    public static BannerColor? Detect(bool outputRedirected, bool machineOutput, Func<string, string?> env, bool vtOk = true)
    {
        if (outputRedirected || machineOutput) return null;
        if (!string.IsNullOrEmpty(env("NO_COLOR"))) return BannerColor.Mono;
        var term = env("TERM") ?? "";
        if (term.Equals("dumb", StringComparison.OrdinalIgnoreCase)) return BannerColor.Mono;
        if (!vtOk) return BannerColor.Mono;
        var ct = env("COLORTERM") ?? "";
        if (ct.Contains("truecolor", StringComparison.OrdinalIgnoreCase) || ct.Contains("24bit", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(env("WT_SESSION")) || OperatingSystem.IsWindows())
            return BannerColor.TrueColor;
        return BannerColor.Ansi256;
    }

    /// <summary>
    /// Writes the banner to the console when it should be shown. Returns true when it was written.
    /// Turns on ANSI colors on Windows consoles; falls back to mono if that fails.
    /// </summary>
    public static bool TryWriteToConsole(string toolName, string? versionLine, bool machineOutput)
    {
        try
        {
            if (Console.IsOutputRedirected || machineOutput) return false;
            bool vt = !OperatingSystem.IsWindows() || WindowsConsole.EnableVirtualTerminal();
            var mode = Detect(Console.IsOutputRedirected, machineOutput, Environment.GetEnvironmentVariable, vt);
            if (mode is null) return false;
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.Out.Write(Render(toolName, versionLine, mode.Value));
            Console.Out.Flush();
            return true;
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private const string Reset = "\u001b[0m";

    private static string Fg(string hex, BannerColor c) => c == BannerColor.TrueColor
        ? "\u001b[38;2;" + Rgb(hex) + "m" : "\u001b[38;5;" + Ansi256(hex) + "m";

    private static string Bg(string hex, BannerColor c) => c == BannerColor.TrueColor
        ? "\u001b[48;2;" + Rgb(hex) + "m" : "\u001b[48;5;" + Ansi256(hex) + "m";

    private static string Rgb(string hex) =>
        Convert.ToInt32(hex[..2], 16) + ";" + Convert.ToInt32(hex.Substring(2, 2), 16) + ";" + Convert.ToInt32(hex.Substring(4, 2), 16);

    private static int Ansi256(string hex) => hex switch
    {
        White => 231, Green => 41, Red => 203, Ink => 233, _ => 15,
    };

    private sealed record Glyphs(string[] Rows, int Width, string[] Colors);

    private static Glyphs Text(string text, Func<int, string> colorAt)
    {
        var rows = new System.Text.StringBuilder[12];
        for (int r = 0; r < 12; r++) rows[r] = new System.Text.StringBuilder();
        var colors = new List<string>();
        for (int i = 0; i < text.Length; i++)
        {
            var g = Font.TryGetValue(text[i], out var found) ? found : Font[' '];
            for (int r = 0; r < 12; r++) rows[r].Append(g[r]);
            for (int k = 0; k < g[0].Length; k++) colors.Add(colorAt(i));
            if (i < text.Length - 1)
            {
                for (int r = 0; r < 12; r++) rows[r].Append('.');
                colors.Add(colorAt(i));
            }
        }
        return new Glyphs(rows.Select(r => r.ToString()).ToArray(), rows[0].Length, colors.ToArray());
    }

    private static bool HasDescender(string text) =>
        text.Any(ch => Font.TryGetValue(ch, out var g) && (g[10].Contains('W') || g[11].Contains('W')));

    private static void Blit(string?[,] px, bool[,] mono, Glyphs g, int x0, int y0, int box)
    {
        for (int r = 0; r < box; r++)
            for (int x = 0; x < g.Width; x++)
                if (g.Rows[r][x] == 'W') { px[y0 + r, x0 + x] = g.Colors[x]; mono[y0 + r, x0 + x] = true; }
    }
}

internal static class WindowsConsole
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

    /// <summary>Turns on ANSI escape handling for stdout. False if the console can't do it.</summary>
    public static bool EnableVirtualTerminal()
    {
        try
        {
            var h = GetStdHandle(-11);
            if (h == IntPtr.Zero || h == new IntPtr(-1)) return false;
            if (!GetConsoleMode(h, out var mode)) return false;
            if ((mode & 0x0004) != 0) return true;
            return SetConsoleMode(h, mode | 0x0004);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }
}
