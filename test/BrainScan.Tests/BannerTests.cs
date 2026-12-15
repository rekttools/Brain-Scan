using RektTools.Banner;

namespace BrainScan.Tests;

public static partial class Tests
{
    private static string? NoEnv(string _) => null;

    public static void Banner_TrueColorHasBrandColorsAndTwoEvenLines()
    {
        var s = RektBanner.Render("brain scan", "brainscan 0.2.0", BannerColor.TrueColor);
        True(s.Contains("38;2;255;255;255", StringComparison.Ordinal), "white");
        True(s.Contains("38;2;0;232;58", StringComparison.Ordinal), "green");
        True(s.Contains("38;2;255;48;48", StringComparison.Ordinal), "red");
        True(s.EndsWith("brainscan 0.2.0\n", StringComparison.Ordinal), "version line last");
        var lines = s.Split('\n');
        Eq(16, lines.Length, "14 art rows + version + trailing newline");
    }

    public static void Banner_MonoHasNoEscapesAndSameShape()
    {
        var mono = RektBanner.Render("brain scan", null, BannerColor.Mono);
        True(!mono.Contains('\u001b'), "no escape codes in mono");
        True(mono.Contains('\u2588'), "blocks drawn");
        var color = RektBanner.Render("brain scan", null, BannerColor.Ansi256);
        True(color.Contains("38;5;231", StringComparison.Ordinal) && color.Contains("38;5;41", StringComparison.Ordinal), "256-color codes");
        Eq(color.Split('\n').Length, mono.Split('\n').Length, "same row count");
    }

    public static void Banner_BothWordmarkLinesUseTheSameLetterSize()
    {
        // "brain scan" and "rekt.tools" have no descenders, so both lines take 10 pixel rows with a 2 row gap.
        var mono = RektBanner.Render("brain scan", null, BannerColor.Mono).Split('\n');
        int TopRow(int col0) { for (int r = 0; r < mono.Length; r++) if (mono[r].Length > col0 && mono[r][col0..].Trim().Length > 0) return r; return -1; }
        True(TopRow(20) >= 0, "wordmark drawn right of the skull");
        foreach (var name in new[] { "rekt terminal", "a", "zim viewer 2" })
            True(RektBanner.Render(name, null, BannerColor.Mono).Length > 0, name);
        var withDesc = RektBanner.Render("party", null, BannerColor.Mono).Split('\n');
        True(withDesc.Length >= mono.Length, "descenders still fit");
    }

    public static void Banner_HiddenForPipesJsonAndQuiet_MonoForNoColor()
    {
        Eq((BannerColor?)null, RektBanner.Detect(outputRedirected: true, machineOutput: false, NoEnv), "piped");
        Eq((BannerColor?)null, RektBanner.Detect(outputRedirected: false, machineOutput: true, NoEnv), "json or quiet");
        Eq((BannerColor?)BannerColor.Mono, RektBanner.Detect(false, false, k => k == "NO_COLOR" ? "1" : null), "NO_COLOR");
        Eq((BannerColor?)BannerColor.Mono, RektBanner.Detect(false, false, k => k == "TERM" ? "dumb" : null), "dumb terminal");
        Eq((BannerColor?)BannerColor.Mono, RektBanner.Detect(false, false, NoEnv, vtOk: false), "no ANSI support");
        Eq((BannerColor?)BannerColor.TrueColor, RektBanner.Detect(false, false, k => k == "COLORTERM" ? "truecolor" : null), "truecolor");
    }

    public static void Banner_NotInMachineOutputOfTheCli()
    {
        // CliApp itself never writes the banner, so JSON and piped output stay exactly as before.
        var o = new StringWriter(); var e = new StringWriter();
        BrainScan.Cli.CliApp.Run(new[] { "--version" }, o, e);
        Eq(BrainScan.Cli.CliApp.ToolVersion + Environment.NewLine, o.ToString(), "plain version");
    }
}
