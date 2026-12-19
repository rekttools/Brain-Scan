using System.Runtime.InteropServices;
using System.Text;

namespace RektTools.Banner;

/// <summary>How much color the terminal can show.</summary>
public enum BannerColor { TrueColor, Ansi16, Ansi256, Mono }

/// <summary>
/// The official rekt.tools CLI startup banner, locked in by Jus on 2026-12-18:
/// Official Branding\rekt.tools\Logo\CLI\CLI_Logo_Final.txt (Kory's hand-edited version of the v3
/// Braille banner), the 15-line monochrome Unicode Braille banner (v3 three-candle mohawk skull +
/// REKT.TOOLS braille wordmark), followed by the tool name and the version line. The banner is
/// monochrome in every color mode, with no ANSI codes.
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
    /// Exact copy of CLI_Logo_Final.txt (15 lines, 83 columns max), written as Unicode escapes
    /// so the Braille characters (U+2800..U+28FF) and the ASCII spaces (U+0020) Kory added survive any source-file encoding.
    /// </summary>
    public static readonly string[] BrailleBanner =
    {
        "\u2800\u2800\u2800\u2800\u2800\u2800\u2800\u2800\u2800\u0020\u2800\u2800\u28FF\u2800\u2800\u2800\u2800\u2800\u2800\u2800\u2800\u2800\u2800\u2800",
        "\u2800\u2800\u2800\u2800\u2800\u2800\u2800\u28B0\u2800\u2800\u0020\u28FF\u28FF\u28FF\u2800\u2800\u2846\u2800\u2800\u2800\u2800\u2800\u2800\u2800",
        "\u2800\u2800\u2800\u2800\u2880\u28C0\u28F8\u28FF\u28FF\u28C0\u28FF\u28FF\u28FF\u28C0\u28FF\u28FF\u28C7\u28C0\u2840\u2800\u2800\u2800\u2800",
        "\u2800\u2800\u2880\u28F4\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28E6\u2840\u2800\u2800",
        "\u2880\u28F4\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28E6\u2840\u2800\u2800\u28FF\u28FF\u28FF\u28FF\u28E4\u2800\u28FF\u28FF\u28FF\u28FF\u28FF\u2800\u28FF\u28FF\u28A0\u28FF\u285F\u2800\u28FF\u28FF\u28FF\u28FF\u28FF\u2800\u2800\u2800\u2800\u28FF\u28FF\u28FF\u28FF\u28FF\u2800\u28E4\u28FF\u28FF\u28FF\u28E4\u2800\u28E4\u28FF\u28FF\u28FF\u28E4\u2800\u0020\u0020\u28FF\u28FF\u2800\u2800\u2800\u28E4\u28FF\u28FF\u28FF\u28FF",
        "\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u2800\u2800\u28FF\u28FF\u2800\u28FF\u28FF\u2800\u28FF\u28FF\u2800\u2800\u2800\u2800\u28FF\u28FF\u28FC\u28FF\u2801\u2800\u2800\u28B8\u28FF\u2847\u2800\u2800\u2800\u2800\u2800\u2800\u28B8\u28FF\u2847\u2800\u2800\u28FF\u28FF\u2800\u0020\u28FF\u28FF\u2800\u28FF\u28FF\u2800\u0020\u28FF\u28FF\u2800\u0020\u28FF\u28FF\u2800\u2800\u2800\u28FF\u28FF\u2800\u2800\u2800",
        "\u28FF\u28FF\u28FF\u28DF\u2819\u28BF\u28FF\u287F\u280B\u28FB\u28FF\u28FF\u28FF\u28E7\u2849\u281B\u283F\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u2800\u2800\u28FF\u28FF\u28E4\u28FF\u283F\u2800\u28FF\u28FF\u28E4\u28E4\u2800\u2800\u28FF\u28FF\u28FF\u284F\u2800\u2800\u2800\u28B8\u28FF\u2847\u2800\u2800\u2800\u2800\u2800\u2800\u28B8\u28FF\u2847\u2800\u2800\u28FF\u28FF\u2800\u0020\u28FF\u28FF\u2800\u28FF\u28FF\u0020\u2800\u28FF\u28FF\u2800\u0020\u28FF\u28FF\u2800\u2800\u2800\u28FF\u28FF\u28E4\u28E4\u2800",
        "\u28FF\u28FF\u28FF\u28FF\u28F7\u2844\u2809\u28A0\u28FE\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28F7\u28E6\u284C\u2819\u28BB\u28FF\u28FF\u28FF\u2800\u2800\u28FF\u28FF\u28FF\u28DF\u2800\u2800\u28FF\u28FF\u281B\u281B\u2800\u2800\u28FF\u28FF\u28BB\u28F7\u2800\u2800\u2800\u28B8\u28FF\u2847\u2800\u2800\u2800\u2800\u2800\u2800\u28B8\u28FF\u2847\u2800\u2800\u28FF\u28FF\u2800\u0020\u28FF\u28FF\u2800\u28FF\u28FF\u0020\u2800\u28FF\u28FF\u2800\u0020\u28FF\u28FF\u2800\u2800\u2800\u2800\u281B\u281B\u28FF\u28FF",
        "\u28FF\u28FF\u28FF\u287F\u280B\u28E0\u28F6\u28C4\u2819\u28BF\u28FF\u28FF\u28FF\u28FF\u281F\u280B\u28C1\u28F4\u28FE\u28FF\u28FF\u28FF\u28FF\u2800\u2800\u28FF\u28FF\u28BB\u28FF\u2840\u2800\u28FF\u28FF\u2800\u2800\u2800\u2800\u28FF\u28FF\u28B8\u28FF\u2846\u2800\u2800\u28B8\u28FF\u2847\u2800\u2800\u28C0\u28C0\u2800\u2800\u28B8\u28FF\u2847\u2800\u2800\u28FF\u28FF\u2800\u0020\u28FF\u28FF\u2800\u28FF\u28FF\u2800\u0020\u28FF\u28FF\u2800\u0020\u28FF\u28FF\u2800\u2800\u2800\u2800\u2800\u2800\u28FF\u28FF",
        "\u28FF\u28FF\u28FF\u28FF\u28FE\u28FF\u28FF\u28FF\u28F7\u28FF\u28FF\u28FF\u28FF\u28E7\u28F6\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u2800\u2800\u28FF\u28FF\u2818\u28FF\u28E7\u2800\u28FF\u28FF\u28FF\u28FF\u28FF\u2800\u28FF\u28FF\u2800\u28FF\u28F7\u2800\u2800\u28B8\u28FF\u2847\u2800\u2800\u28FF\u28FF\u2800\u2800\u28B8\u28FF\u2847\u2800\u2800\u281B\u28FF\u28FF\u28FF\u281B\u2800\u0020\u281B\u28FF\u28FF\u28FF\u281B\u2800\u0020\u28FF\u28FF\u28FF\u28FF\u2800\u28FF\u28FF\u28FF\u28FF\u281B",
        "\u2819\u28BF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u287F\u280B",
        "\u2800\u2800\u2819\u28BF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u287F\u280B\u2800\u2800",
        "\u2800\u2800\u2800\u2800\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u28FF\u2800\u2800\u2800\u2800",
        "\u2800\u2800\u2800\u2800\u28BF\u28FF\u28FF\u28FF\u2847\u28B8\u28FF\u28FF\u28FF\u2847\u28B8\u28FF\u28FF\u28FF\u287F\u2800\u2800\u2800\u2800",
        "\u2800\u2800\u2800\u2800\u2800\u2819\u28BF\u28FF\u2847\u28B8\u28FF\u28FF\u28FF\u2847\u28B8\u28FF\u287F\u280B\u2800\u2800\u2800\u2800\u2800",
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

    /// <summary>
    /// Renders the 15-line Braille banner, then the tool name and (when given) the version line below it,
    /// each ending with a newline. The official banner is monochrome, so <paramref name="color"/> does not change it.
    /// </summary>
    public static string Render(string toolName, string? versionLine, BannerColor color)
    {
        _ = color;
        var sb = new StringBuilder();
        foreach (var line in BrailleBanner)
        {
            sb.Append(line);
            sb.Append('\n');
        }
        sb.Append('\n');
        sb.Append(string.IsNullOrWhiteSpace(toolName) ? "rekt.tools" : toolName.Trim());
        sb.Append('\n');
        if (!string.IsNullOrWhiteSpace(versionLine))
        {
            sb.Append(versionLine.Trim());
            sb.Append('\n');
        }
        return sb.ToString();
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
