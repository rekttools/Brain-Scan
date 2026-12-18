using RektTools.Banner;

namespace BrainScan.Tests;

public static partial class Tests
{
    private static string? NoEnv(string _) => null;

    public static void Banner_TrueColorHasBrandColorsAndTwoEvenLines()
    {
        var s = RektBanner.Render("brain scan", "brainscan 0.2.2", BannerColor.TrueColor);
        True(s.Contains("38;2;255;255;255", StringComparison.Ordinal), "white skull");
        True(s.Contains("38;2;0;250;67", StringComparison.Ordinal), "v3 green #00FA43");
        True(s.Contains("38;2;252;28;36", StringComparison.Ordinal), "v3 red #FC1C24");
        True(s.Contains("38;2;230;184;76", StringComparison.Ordinal), "gold >_ #E6B84C");
        True(s.Contains("38;2;212;175;55", StringComparison.Ordinal), "gold dot #D4AF37");
        True(s.Contains("brainscan 0.2.2", StringComparison.Ordinal), "version line included");
        var lines = s.Split('\n');
        Eq(10, lines.Length, "9 compact v3 mohawk skull rows + trailing newline");
    }

    public static void Banner_MonoHasNoEscapesAndSameShape()
    {
        var mono = RektBanner.Render("brain scan", null, BannerColor.Mono);
        True(!mono.Contains('\u001b'), "no escape codes in mono");
        True(mono.Contains('\u2588'), "blocks drawn");
        True(mono.Contains(">_ brain scan", StringComparison.Ordinal), "tool name in mono");
        True(mono.Contains("rekt.tools  CLI", StringComparison.Ordinal), "rekt.tools CLI in mono");
        var c16 = RektBanner.Render("brain scan", null, BannerColor.Ansi16);
        True(c16.Contains("91m", StringComparison.Ordinal) && c16.Contains("92m", StringComparison.Ordinal), "16-color codes");
        var c256 = RektBanner.Render("brain scan", null, BannerColor.Ansi256);
        True(c256.Contains("38;5;231", StringComparison.Ordinal) && c256.Contains("38;5;47", StringComparison.Ordinal), "256-color codes");
        Eq(c16.Split('\n').Length, mono.Split('\n').Length, "same row count");
        Eq(c256.Split('\n').Length, mono.Split('\n').Length, "same row count 256");
    }

    public static void Banner_BothWordmarkLinesUseTheSameLetterSize()
    {
        var mono = RektBanner.Render("brain scan", "brainscan 0.2.2", BannerColor.Mono).Split('\n');
        Eq(10, mono.Length, "9 art rows + trailing newline");
        True(mono[3].Contains(">_ brain scan", StringComparison.Ordinal), "tool name right of skull");
        True(mono[4].Contains("rekt.tools  CLI", StringComparison.Ordinal), "rekt.tools right of skull");
        True(mono[6].Contains("brainscan 0.2.2", StringComparison.Ordinal), "version right of skull");
        foreach (var name in new[] { "rekt-terminal", "a", "zim viewer 2" })
        {
            var rendered = RektBanner.Render(name, null, BannerColor.Mono);
            var rows = rendered.Split('\n');
            Eq(10, rows.Length, name + " is 9 rows + trailing newline");
            True(rows.Max(r => r.Length) <= 80, name + " fits in 80 columns");
        }
    }

    public static void Banner_HiddenForPipesJsonAndQuiet_MonoForNoColor()
    {
        Eq((BannerColor?)null, RektBanner.Detect(outputRedirected: true, machineOutput: false, NoEnv), "piped");
        Eq((BannerColor?)null, RektBanner.Detect(outputRedirected: false, machineOutput: true, NoEnv), "json or quiet");
        Eq((BannerColor?)BannerColor.Mono, RektBanner.Detect(false, false, k => k == "NO_COLOR" ? "1" : null), "NO_COLOR");
        Eq((BannerColor?)BannerColor.Mono, RektBanner.Detect(false, false, k => k == "TERM" ? "dumb" : null), "dumb terminal");
        Eq((BannerColor?)BannerColor.Mono, RektBanner.Detect(false, false, NoEnv, vtOk: false), "no ANSI support");
        Eq((BannerColor?)BannerColor.TrueColor, RektBanner.Detect(false, false, k => k == "COLORTERM" ? "truecolor" : null), "truecolor");
        Eq((BannerColor?)BannerColor.Ansi16, RektBanner.Detect(false, false, k => k == "TERM" ? "xterm" : null), "16-color fallback");
    }

    public static void Banner_NotInMachineOutputOfTheCli()
    {
        var o = new StringWriter(); var e = new StringWriter();
        BrainScan.Cli.CliApp.Run(new[] { "--version" }, o, e);
        Eq(BrainScan.Cli.CliApp.ToolVersion + Environment.NewLine, o.ToString(), "plain version");
    }
}
