using System.Security.Cryptography;
using System.Text.Json;

namespace BrainScan.Tests;

public static partial class Tests
{
    private static string ProfileDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "terminal-profile"))) dir = dir.Parent;
        if (dir is null) throw new Exception("terminal-profile folder not found above the test binaries");
        return Path.Combine(dir.FullName, "terminal-profile");
    }

    public static void TerminalProfile_FragmentIsValidAndUsesVt323()
    {
        var text = File.ReadAllText(Path.Combine(ProfileDir(), "BrainScan.fragment.json"))
            .Replace("{{START}}", "C:\\\\x\\\\start.ps1").Replace("{{DIR}}", "C:\\\\Tools\\\\BrainScan").Replace("{{ICON}}", "C:\\\\x\\\\Brain-Scan.ico");
        using var doc = JsonDocument.Parse(text);
        var p = doc.RootElement.GetProperty("profiles")[0];
        Eq("Brain Scan", p.GetProperty("name").GetString(), "profile name");
        Eq("VT323", p.GetProperty("font").GetProperty("face").GetString(), "font face");
        Eq(14, p.GetProperty("font").GetProperty("size").GetInt32(), "font size");
        True(Guid.TryParse(p.GetProperty("guid").GetString(), out _), "guid");
        var cmd = p.GetProperty("commandline").GetString()!;
        True(cmd.Contains("-NoExit", StringComparison.Ordinal) && cmd.StartsWith("powershell.exe", StringComparison.Ordinal), "opens PowerShell and stays open");
        Eq("C:\\Tools\\BrainScan", p.GetProperty("startingDirectory").GetString(), "starting folder");
        Eq("C:\\x\\Brain-Scan.ico", p.GetProperty("icon").GetString(), "icon");
        var scheme = p.GetProperty("colorScheme").GetString();
        True(doc.RootElement.GetProperty("schemes").EnumerateArray().Any(s => s.GetProperty("name").GetString() == scheme), "colour scheme is defined in the fragment");
    }

    public static void TerminalProfile_FontLigaturesAreTurnedOff()
    {
        // VT323 has an "fi" ligature that is one cell wide and shows "fi le" with a gap in a terminal grid.
        var text = File.ReadAllText(Path.Combine(ProfileDir(), "BrainScan.fragment.json"));
        using var doc = JsonDocument.Parse(text);
        var font = doc.RootElement.GetProperty("profiles")[0].GetProperty("font");
        Eq("VT323", font.GetProperty("face").GetString(), "font face");
        var features = font.GetProperty("features");
        foreach (var tag in new[] { "liga", "calt", "clig", "dlig" })
            Eq(0, features.GetProperty(tag).GetInt32(), "font feature " + tag + " is off");
        var install = File.ReadAllText(Path.Combine(ProfileDir(), "install.ps1"));
        True(install.Contains("font.features", StringComparison.Ordinal), "installer checks the written fragment keeps the features off");
    }

    public static void TerminalProfile_FontAndLicenseAreBundled()
    {
        var fonts = Path.Combine(ProfileDir(), "fonts");
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(fonts, "VT323-Regular.ttf"))));
        Eq("CF4DE751ADA78CEAC033DBE16A687742939995B77BC2A052AE17A4957958594D", hash, "VT323 font file is the official one");
        True(File.ReadAllText(Path.Combine(fonts, "OFL.txt")).Contains("SIL OPEN FONT LICENSE Version 1.1", StringComparison.Ordinal), "OFL text");
    }

    public static void TerminalProfile_ScriptsInstallOverwriteAndUninstallRemoves()
    {
        var dir = ProfileDir();
        var install = File.ReadAllText(Path.Combine(dir, "install.ps1"));
        var uninstall = File.ReadAllText(Path.Combine(dir, "uninstall.ps1"));
        True(install.Contains("Windows Terminal\\Fragments\\BrainScan", StringComparison.Ordinal), "fragment folder");
        True(install.Contains("CurrentVersion\\Fonts", StringComparison.Ordinal) && install.Contains("HKCU:", StringComparison.Ordinal), "per-user font registration");
        True(install.Contains("-p \"Brain Scan\"", StringComparison.Ordinal), "shortcut runs wt -p");
        True(install.Contains("BackupDir", StringComparison.Ordinal) && install.Contains("Move-Item", StringComparison.Ordinal), "backup only when -BackupDir is passed");
        True(!install.Contains("TerminalProfile-backup", StringComparison.Ordinal), "install does not create a backup stamp");
        True(install.Contains("Copy-Item", StringComparison.Ordinal) && install.Contains("-Force", StringComparison.Ordinal), "install overwrites in place");
        True(uninstall.Contains("[System.IO.File]::Delete", StringComparison.Ordinal), "uninstall removes its own files");
        True(uninstall.Contains("[System.IO.Directory]::Delete", StringComparison.Ordinal), "uninstall removes its own folders");
        True(uninstall.Contains("Fragments\\BrainScan", StringComparison.Ordinal), "uninstall removes the empty fragment folder");
        True(uninstall.Contains("TerminalProfile-backup", StringComparison.Ordinal), "uninstall removes old backup stamps");
        True(uninstall.Contains("KeepFont", StringComparison.Ordinal), "font can be kept");
        True(!uninstall.Contains("Move-Item", StringComparison.Ordinal), "uninstall does not move files aside");
        True(!install.Contains("Remove-Item ", StringComparison.OrdinalIgnoreCase) && !uninstall.Contains("Remove-Item ", StringComparison.OrdinalIgnoreCase), "scripts do not call Remove-Item");
        True(!install.Contains("rd /s", StringComparison.OrdinalIgnoreCase) && !uninstall.Contains("rd /s", StringComparison.OrdinalIgnoreCase), "scripts do not call rd /s");
        True(install.All(c => c < 128) && uninstall.All(c => c < 128), "scripts are plain ASCII");
    }

    public static void TerminalProfile_IconIsTheApprovedMultiSizeIco()
    {
        var ico = Path.GetFullPath(Path.Combine(ProfileDir(), "..", "assets", "icon", "Brain-Scan.ico"));
        var b = File.ReadAllBytes(ico);
        Eq(0, b[0] + b[1], "reserved"); Eq(1, (int)b[2], "type is icon");
        int n = b[4] + (b[5] << 8);
        var sizes = Enumerable.Range(0, n).Select(i => b[6 + i * 16] == 0 ? 256 : b[6 + i * 16]).OrderBy(x => x).ToArray();
        Eq("16,24,32,48,64,128,256", string.Join(",", sizes), "icon sizes");
    }
}
