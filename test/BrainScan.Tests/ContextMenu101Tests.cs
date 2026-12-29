using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace BrainScan.Tests;

public static partial class Tests
{
    private static string RepoRootMenu()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "installer", "install-context-menu.ps1")))
            dir = dir.Parent;
        if (dir is null) throw new Exception("install-context-menu.ps1 not found");
        return dir.FullName;
    }

    private static string RetiredRoot() => "C:" + "\\" + "Pro" + "jects";

    private static (int Code, string Out, string Err) PowerShellFile(string script, params string[] args)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(script);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var outp = proc.StandardOutput.ReadToEnd();
        var err = proc.StandardError.ReadToEnd();
        proc.WaitForExit(120000);
        return (proc.ExitCode, outp, err);
    }

    [SupportedOSPlatform("windows")]
    private static string MenuSnapshot()
    {
        string[] keys =
        {
            @"Software\Classes\SystemFileAssociations\.gguf\shell\BrainScan",
            @"Software\Classes\Directory\shell\BrainScan",
            @"Software\Classes\Directory\Background\shell\BrainScan",
        };
        var parts = new List<string>();
        foreach (var key in keys)
        {
            using var k = Registry.CurrentUser.OpenSubKey(key);
            using var cmd = Registry.CurrentUser.OpenSubKey(key + @"\command");
            parts.Add(key + "=" + (k?.GetValue("")?.ToString() ?? "<missing>") + "|" + (k?.GetValue("Icon")?.ToString() ?? "") + "|" + (cmd?.GetValue("")?.ToString() ?? ""));
        }
        return string.Join("\n", parts);
    }

    [SupportedOSPlatform("windows")]
    public static void ContextMenu_DryRunPrintsValuesAndDoesNotWrite()
    {
        var root = RepoRootMenu();
        var script = Path.Combine(root, "installer", "install-context-menu.ps1");
        var uninstall = Path.Combine(root, "installer", "uninstall-context-menu.ps1");
        var icon = Path.Combine(root, "assets", "icon", "Brain-Scan.ico");
        var dir = Dir("menu-dry");
        var exe = Path.Combine(dir, "brainscan.exe");
        var destIcon = Path.Combine(dir, "Brain-Scan.ico");
        File.WriteAllBytes(exe, new byte[] { 0x4D, 0x5A });
        File.Copy(icon, destIcon, overwrite: true);
        var beforeHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(destIcon)));
        var before = MenuSnapshot();
        try
        {
            var (code, stdout, stderr) = PowerShellFile(script, "-DryRun", "-ExePath", exe);
            Eq(0, code, stderr + stdout);
            True(stdout.Contains("Dry run: no files were copied and no registry keys were written.", StringComparison.Ordinal), stdout);
            True(!stdout.Contains("Would copy icon:", StringComparison.Ordinal), stdout);
            True(stdout.Contains("HKCU:\\Software\\Classes\\SystemFileAssociations\\.gguf\\shell\\BrainScan", StringComparison.Ordinal), stdout);
            True(stdout.Contains("HKCU:\\Software\\Classes\\Directory\\shell\\BrainScan", StringComparison.Ordinal), stdout);
            True(stdout.Contains("HKCU:\\Software\\Classes\\Directory\\Background\\shell\\BrainScan", StringComparison.Ordinal), stdout);
            True(stdout.Contains("check \"%1\" --full --pause", StringComparison.Ordinal), stdout);
            True(stdout.Contains("check \"%1\\.\" --full --pause", StringComparison.Ordinal), stdout);
            True(stdout.Contains("check \"%V\\.\" --full --pause", StringComparison.Ordinal), stdout);
            True(stdout.Contains("System32\\conhost.exe", StringComparison.OrdinalIgnoreCase), stdout);
            True(stdout.Contains("Icon: " + destIcon, StringComparison.OrdinalIgnoreCase), stdout);
            True(!stdout.Contains("cmd.exe", StringComparison.OrdinalIgnoreCase), stdout);
            Eq(beforeHash, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(destIcon))), "existing icon unchanged");

            File.Delete(destIcon);
            var (missingCode, missingOut, missingErr) = PowerShellFile(script, "-DryRun", "-ExePath", exe);
            Eq(0, missingCode, missingErr + missingOut);
            True(missingOut.Contains("Would copy icon:", StringComparison.Ordinal), missingOut);
            True(missingOut.Contains(icon, StringComparison.OrdinalIgnoreCase), missingOut);
            True(!File.Exists(destIcon), "dry run did not copy the icon");

            File.WriteAllBytes(destIcon, new byte[] { 1, 2, 3, 4 });
            var (diffCode, diffOut, diffErr) = PowerShellFile(script, "-DryRun", "-ExePath", exe);
            True(diffCode != 0, "different icon must fail");
            True((diffErr + diffOut).Contains("not overwritten", StringComparison.OrdinalIgnoreCase), diffErr + diffOut);
            Eq("01020304", Convert.ToHexString(File.ReadAllBytes(destIcon)), "different icon left in place");

            var (quoteCode, quoteOut, quoteErr) = PowerShellFile(script, "-DryRun", "-ExePath", exe + "\"");
            True(quoteCode != 0, "quote must fail");
            True((quoteErr + quoteOut).Contains("quote", StringComparison.OrdinalIgnoreCase), quoteErr + quoteOut);

            var retired = Path.Combine(RetiredRoot(), "brainscan.exe");
            var (retiredCode, retiredOut, retiredErr) = PowerShellFile(script, "-DryRun", "-ExePath", retired);
            True(retiredCode != 0, "retired path must fail");
            True((retiredErr + retiredOut).Contains("cannot be registered", StringComparison.OrdinalIgnoreCase), retiredErr + retiredOut);
            True(!(retiredErr + retiredOut).Contains("retired projects folder", StringComparison.OrdinalIgnoreCase), retiredErr + retiredOut);

            var (uCode, uOut, uErr) = PowerShellFile(uninstall, "-DryRun");
            Eq(0, uCode, uErr + uOut);
            True(uOut.Contains("Dry run: no registry keys were removed.", StringComparison.Ordinal), uOut);
            True(uOut.Contains("HKCU:\\Software\\Classes\\SystemFileAssociations\\.gguf\\shell\\BrainScan", StringComparison.Ordinal), uOut);
            True(uOut.Contains("HKCU:\\Software\\Classes\\Directory\\shell\\BrainScan", StringComparison.Ordinal), uOut);
            True(uOut.Contains("HKCU:\\Software\\Classes\\Directory\\Background\\shell\\BrainScan", StringComparison.Ordinal), uOut);
        }
        finally
        {
            Eq(before, MenuSnapshot(), "registry was not changed");
        }
    }

    public static void ContextMenu_ScriptsDoNotNameTheRetiredFolder()
    {
        var needle = RetiredRoot();
        var escaped = "C:" + "\\\\" + "Pro" + "jects";
        var root = RepoRootMenu();
        var roots = new[]
        {
            Path.Combine(root, "source"),
            Path.Combine(root, "installer"),
            Path.Combine(root, "test", "BrainScan.Tests"),
            Path.Combine(root, "terminal-profile"),
        };
        var files = new List<string>
        {
            Path.Combine(root, "README.md"),
            Path.Combine(root, "CHANGELOG.md"),
        };
        foreach (var start in roots)
        {
            foreach (var file in Directory.EnumerateFiles(start, "*", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                files.Add(file);
            }
        }
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            True(!text.Contains(needle, StringComparison.OrdinalIgnoreCase), file);
            True(!text.Contains(escaped, StringComparison.OrdinalIgnoreCase), file);
        }
        var install = File.ReadAllText(Path.Combine(root, "installer", "install-context-menu.ps1"));
        True(install.Contains("HKCU:\\Software\\Classes\\", StringComparison.Ordinal), "HKCU only");
        True(!install.Contains("HKLM:", StringComparison.OrdinalIgnoreCase), "no HKLM");
        True(install.Contains("[switch]$DryRun", StringComparison.Ordinal), "dry run switch");
        True(install.Contains("Brain-Scan.ico", StringComparison.Ordinal), "icon name");
        var wxs = File.ReadAllText(Path.Combine(root, "installer", "msi", "BrainScan.wxs"));
        True(wxs.Contains("Brain-Scan.ico", StringComparison.Ordinal), "msi ships the icon");
        True(wxs.Contains("INSTALLFOLDER", StringComparison.Ordinal) && wxs.IndexOf("FilIcon", StringComparison.Ordinal) < wxs.IndexOf("DirContextMenu", StringComparison.Ordinal), "icon is in the install folder");
    }
}
