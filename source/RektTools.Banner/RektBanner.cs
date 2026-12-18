using System.Runtime.InteropServices;
using System.Text;

namespace RektTools.Banner;

/// <summary>How much color the terminal can show.</summary>
public enum BannerColor { TrueColor, Ansi16, Ansi256, Mono }

/// <summary>
/// The official rekt.tools CLI startup banner (v3 mohawk skull pack, Dec 17, 2026):
/// 9-line compact octagonal skull with red/green/red 3-candle mohawk, red X left eye (#FC1C24),
/// green > right eye (#00FA43), and two tooth splits, paired with the official compact lockup
/// (>_ tool name, rekt.tools CLI, version / LOCAL TOOLS · YOUR MACHINE).
/// Supports 24-bit TrueColor, 16-color/256-color ANSI fallbacks, and plain Mono (NO_COLOR).
/// </summary>
public static class RektBanner
{
    public const string White = "FFFFFF";
    public const string Green = "00FA43";
    public const string Red = "FC1C24";
    public const string Gold = "D4AF37";
    public const string GoldBright = "E6B84C";
    public const string Muted = "8B95A7";

    /// <summary>
    /// Hand-cleaned 9-row (16x18 px) v3 mohawk skull from Official Branding\rekt.tools\Logo\CLI\rekt_cli_v3_compact_banner.txt.
    /// W = #FFFFFF, R = #FC1C24 (mohawk sides + left X eye), G = #00FA43 (mohawk center + right > eye), . = background.
    /// </summary>
    private static readonly string[] Skull =
    {
        ".......GG.......",
        ".....R.GG.R.....",
        ".....RRGGRR.....",
        "...WWWWWWWWWW...",
        "..WWWWWWWWWWWW..",
        ".WWWWWWWWWWWWWW.",
        "WWWWWWWWWWWWWWWW",
        "WWWWWWWWWWWWWWWW",
        "WWRWWRWWWGGWWWWW",
        "WWRRRRWWWWGGGWWW",
        "WWWRRWWWWWWGGGWW",
        "WWRRRRWWWGGGWWWW",
        "WWRWWRWWWGGWWWWW",
        ".WWWWWWWWWWWWWW.",
        "..WWWWWWWWWWWW..",
        "...WWWWWWWWWW...",
        "...WWW.WW.WWW...",
        "....WW.WW.WW....",
    };

    /// <summary>Decides whether to show the banner and in what color mode. Null means do not show it.</summary>
    public static BannerColor? Detect(bool outputRedirected, bool machineOutput, Func<string, string?>? getEnv = null, bool vtOk = true)
    {
        if (outputRedirected || machineOutput) return null;
        getEnv ??= Environment.GetEnvironmentVariable;
        if (!string.IsNullOrEmpty(getEnv("NO_COLOR"))) return BannerColor.Mono;
        var term = getEnv("TERM") ?? "";
        if (term.Equals("dumb", StringComparison.OrdinalIgnoreCase)) return BannerColor.Mono;
        if (!vtOk) return BannerColor.Mono;
        var ct = getEnv("COLORTERM") ?? "";
        if (ct.Contains("truecolor", StringComparison.OrdinalIgnoreCase) || ct.Contains("24bit", StringComparison.OrdinalIgnoreCase))
            return BannerColor.TrueColor;
        if (!string.IsNullOrEmpty(getEnv("WT_SESSION")) || !string.IsNullOrEmpty(getEnv("VSCODE_PID")))
            return BannerColor.TrueColor;
        if (term.Contains("256color", StringComparison.OrdinalIgnoreCase))
            return BannerColor.Ansi256;
        if (term.Contains("16color", StringComparison.OrdinalIgnoreCase) || term.Equals("xterm", StringComparison.OrdinalIgnoreCase))
            return BannerColor.Ansi16;
        return BannerColor.TrueColor;
    }

    /// <summary>Writes the banner to Console.Out when interactive and not machine output. Returns true if shown.</summary>
    public static bool TryWriteToConsole(string toolName, string? versionLine, bool machineOutput)
    {
        bool vtOk = TryEnableWindowsVt();
        var mode = Detect(Console.IsOutputRedirected, machineOutput, vtOk: vtOk);
        if (mode is null) return false;
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.Out.Write(Render(toolName, versionLine, mode.Value));
            return true;
        }
        catch { return false; }
    }

    /// <summary>Renders the 9-line v3 mohawk skull compact startup banner, ending with a newline.</summary>
    public static string Render(string toolName, string? versionLine, BannerColor color)
    {
        var sb = new StringBuilder();
        string name = string.IsNullOrWhiteSpace(toolName) ? "rekt.tools" : toolName.Trim();
        string subtitle = string.IsNullOrWhiteSpace(versionLine) ? "LOCAL TOOLS \u00B7 YOUR MACHINE" : versionLine.Trim();

        for (int row = 0; row < 9; row++)
        {
            int y = row * 2;
            RenderSkullRow(sb, Skull[y], Skull[y + 1], color);

            if (row == 3)
            {
                sb.Append("   ");
                AppendText(sb, color, ">_ ", 'B', bold: true);
                AppendText(sb, color, name.ToLowerInvariant(), 'W', bold: true);
            }
            else if (row == 4)
            {
                sb.Append("   ");
                AppendText(sb, color, "rekt", 'R');
                AppendText(sb, color, ".", 'D');
                AppendText(sb, color, "tools", 'G');
                AppendText(sb, color, "  CLI", 'M');
            }
            else if (row == 6)
            {
                sb.Append("   ");
                AppendText(sb, color, subtitle, 'M');
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static void RenderSkullRow(StringBuilder sb, string top, string bot, BannerColor color)
    {
        char lastFg = '.', lastBg = '.';
        for (int x = 0; x < top.Length; x++)
        {
            char hi = top[x], lo = bot[x];
            if (hi == '.' && lo == '.')
            {
                if (color != BannerColor.Mono && (lastFg != '.' || lastBg != '.'))
                {
                    sb.Append("\x1b[0m");
                    lastFg = '.';
                    lastBg = '.';
                }
                sb.Append(' ');
            }
            else if (hi == lo)
            {
                Emit(sb, color, hi, '.', ref lastFg, ref lastBg);
                sb.Append('\u2588');
            }
            else if (lo == '.')
            {
                Emit(sb, color, hi, '.', ref lastFg, ref lastBg);
                sb.Append('\u2580');
            }
            else if (hi == '.')
            {
                Emit(sb, color, lo, '.', ref lastFg, ref lastBg);
                sb.Append('\u2584');
            }
            else
            {
                Emit(sb, color, hi, lo, ref lastFg, ref lastBg);
                sb.Append('\u2580');
            }
        }
        if (color != BannerColor.Mono && (lastFg != '.' || lastBg != '.'))
            sb.Append("\x1b[0m");
    }

    private static void AppendText(StringBuilder sb, BannerColor mode, string text, char colorCode, bool bold = false)
    {
        if (mode == BannerColor.Mono)
        {
            sb.Append(text);
            return;
        }
        if (bold) sb.Append("\x1b[1m");
        sb.Append(Ansi(mode, colorCode, isBg: false));
        sb.Append(text);
        sb.Append("\x1b[0m");
    }

    private static void Emit(StringBuilder sb, BannerColor mode, char fg, char bg, ref char lastFg, ref char lastBg)
    {
        if (mode == BannerColor.Mono) return;
        if (fg == lastFg && bg == lastBg) return;
        if (bg == '.' && lastBg != '.') { sb.Append("\x1b[0m"); lastFg = '.'; lastBg = '.'; }
        if (fg != lastFg) sb.Append(Ansi(mode, fg, isBg: false));
        if (bg != '.' && bg != lastBg) sb.Append(Ansi(mode, bg, isBg: true));
        lastFg = fg;
        lastBg = bg;
    }

    private static string Ansi(BannerColor mode, char c, bool isBg)
    {
        if (mode == BannerColor.Ansi16)
        {
            int fgCode = c switch
            {
                'G' => 92,
                'R' => 91,
                'B' => 93,
                'D' => 33,
                'M' => 90,
                _ => 97,
            };
            int code = isBg ? fgCode + 10 : fgCode;
            return $"\x1b[{code}m";
        }
        int p = isBg ? 48 : 38;
        if (mode == BannerColor.Ansi256)
        {
            int code = c switch
            {
                'G' => 47,
                'R' => 196,
                'B' => 179,
                'D' => 178,
                'M' => 103,
                _ => 231,
            };
            return $"\x1b[{p};5;{code}m";
        }
        return c switch
        {
            'G' => $"\x1b[{p};2;0;250;67m",
            'R' => $"\x1b[{p};2;252;28;36m",
            'B' => $"\x1b[{p};2;230;184;76m",
            'D' => $"\x1b[{p};2;212;175;55m",
            'M' => $"\x1b[{p};2;139;149;167m",
            _ => $"\x1b[{p};2;255;255;255m",
        };
    }

    private static bool TryEnableWindowsVt()
    {
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            var handle = GetStdHandle(-11);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return false;
            if (!GetConsoleMode(handle, out uint mode)) return false;
            return (mode & 0x0004) != 0 || SetConsoleMode(handle, mode | 0x0004);
        }
        catch { return false; }
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int nStdHandle);
    [DllImport("kernel32.dll")] private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);
}
