using System.Text;
using RektTools.Banner;

namespace BrainScan.Tests;

public static partial class Tests
{
    private static string? NoEnv(string _) => null;

    private static readonly BannerColor[] AllModes = { BannerColor.TrueColor, BannerColor.Ansi16, BannerColor.Ansi256, BannerColor.Mono };

    private static string OfficialBannerPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "test", "fixtures", "official-cli-banner-v3.txt")))
            dir = dir.Parent;
        if (dir is null) throw new FileNotFoundException("official-cli-banner-v3.txt is missing from test/fixtures.");
        return Path.Combine(dir.FullName, "test", "fixtures", "official-cli-banner-v3.txt");
    }

    private static string[] BannerLines(BannerColor mode, string? version = "brainscan 1.0.1", string name = "brain scan")
        => RektBanner.Render(name, version, mode).Split('\n');

    public static void Banner_IsTheOfficial15LineBrailleBanner()
    {
        Eq(15, RektBanner.BrailleBanner.Length, "15 banner lines");
        foreach (var mode in AllModes)
        {
            var rows = BannerLines(mode);
            for (int i = 0; i < 15; i++)
                Eq(RektBanner.BrailleBanner[i], rows[i], mode + " row " + (i + 1) + " is the official Braille line");
            foreach (var line in rows.Take(15))
            {
                True(line.Length <= 80, mode + " line fits in 80 columns");
                True(line.All(c => c >= '\u2800' && c <= '\u28FF'), mode + " line is only Unicode Braille (U+2800..U+28FF), with no ASCII spaces");
            }
            True(rows.Take(15).Any(l => l.Contains('\u28FF')), mode + " has full Braille cells");
        }
        var officialPath = OfficialBannerPath();
        True(File.Exists(officialPath), "official banner fixture is present");
        var official = File.ReadAllText(officialPath, new UTF8Encoding(false)).Replace("\r\n", "\n");
        Eq(official, string.Join("\n", RektBanner.BrailleBanner) + "\n", "built-in banner matches the official file byte for byte");
    }

    public static void Banner_IsMonochromeWithNoAnsiInAnyMode()
    {
        var mono = RektBanner.Render("brain scan", "brainscan 1.0.1", BannerColor.Mono);
        True(!mono.Contains('\u001b'), "no escape codes in mono");
        foreach (var mode in AllModes)
        {
            var s = RektBanner.Render("brain scan", "brainscan 1.0.1", mode);
            True(!s.Contains('\u001b'), mode + " has no ANSI escape codes");
            Eq(mono, s, mode + " renders the same monochrome banner");
        }
        True(!mono.Contains('\u2588') && !mono.Contains('\u2580') && !mono.Contains('\u2584'), "old block-drawing skull is gone");
    }

    public static void Banner_ToolNameAndVersionSitBelowTheBanner()
    {
        foreach (var mode in AllModes)
        {
            var rows = BannerLines(mode);
            Eq(19, rows.Length, mode + ": 15 banner lines + blank line + tool name + version line + trailing newline");
            Eq("", rows[15], mode + " blank line under the banner");
            Eq("brain scan", rows[16], mode + " tool name below the banner");
            Eq("brainscan 1.0.1", rows[17], mode + " version line below the tool name");
            Eq("", rows[18], mode + " trailing newline");
            var all = string.Join("\n", rows);
            True(!all.Contains("LOCAL TOOLS", StringComparison.Ordinal), mode + " no old tagline");
            True(!all.Contains("YOUR MACHINE", StringComparison.Ordinal), mode + " no old tagline");
        }
        var noVersion = BannerLines(BannerColor.Mono, null);
        Eq(18, noVersion.Length, "no version: 15 banner lines + blank + tool name + trailing newline");
        Eq("brain scan", noVersion[16], "tool name is last without a version line");
        foreach (var name in new[] { "rekt-terminal", "a", "zim viewer 2" })
        {
            var rows = BannerLines(BannerColor.Mono, null, name);
            Eq(name, rows[16], name + " shown below the banner");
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
