using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    private static string MsiExeCommand102()
    {
        var doc = XDocument.Load(Path.Combine(RepoRoot102(), "installer", "msi", "BrainScan.wxs"));
        var action = doc.Descendants().FirstOrDefault(e =>
            e.Name.LocalName == "CustomAction" &&
            string.Equals((string?)e.Attribute("Id"), "RemoveBrainScanContextMenu", StringComparison.Ordinal));
        if (action is null) throw new Exception("RemoveBrainScanContextMenu present");
        True(string.Equals((string?)action.Attribute("Execute"), "deferred", StringComparison.Ordinal), "deferred");
        True(string.Equals((string?)action.Attribute("Impersonate"), "no", StringComparison.Ordinal), "runs as SYSTEM");
        return (string?)action.Attribute("ExeCommand") ?? "";
    }

    // Red Team: the deferred SYSTEM action runs the installed uninstall script with -File and passes the
    // install folder as a literal parameter, never interpolated into -Command.
    public static void RedTeam102_MsiUninstallUsesFileScriptNotCommand()
    {
        var exe = MsiExeCommand102();
        True(exe.StartsWith("WindowsPowerShell\\v1.0\\powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ", StringComparison.Ordinal), "powershell -File form: " + exe);
        True(!exe.Contains("-Command", StringComparison.OrdinalIgnoreCase), "no -Command");
        True(exe.Contains("-File \"[INSTALLFOLDER]context-menu\\uninstall-context-menu.ps1\"", StringComparison.Ordinal), "script path is the installed context-menu folder: " + exe);
        True(exe.Contains("-InstallFolder \"[INSTALLFOLDER].\"", StringComparison.Ordinal), "install folder passed with trailing dot so the closing quote is not escaped: " + exe);
        True(!exe.Contains("$", StringComparison.Ordinal), "no inline PowerShell code");

        var wxs = File.ReadAllText(Path.Combine(RepoRoot102(), "installer", "msi", "BrainScan.wxs"));
        True(wxs.Contains("<Directory Id=\"DirContextMenu\" Name=\"context-menu\">", StringComparison.Ordinal), "context-menu directory");
        True(wxs.Contains("Source=\"$(var.PayloadDir)\\context-menu\\uninstall-context-menu.ps1\"", StringComparison.Ordinal), "uninstall script installed under context-menu");

        // Brackets: only [INSTALLFOLDER] tokens.
        var without = exe.Replace("[INSTALLFOLDER]", "");
        True(without.IndexOf('[') < 0 && without.IndexOf(']') < 0, "brackets other than [INSTALLFOLDER]");
        var expanded = exe.Replace("[INSTALLFOLDER]", @"C:\Program Files\Brain Scan\");
        expanded = Regex.Replace(expanded, @"\[[^\]]*\]", "");
        True(expanded.EndsWith("-InstallFolder \"C:\\Program Files\\Brain Scan\\.\"", StringComparison.Ordinal), "expanded trailing dot: " + expanded);
        True(expanded.Contains("-File \"C:\\Program Files\\Brain Scan\\context-menu\\uninstall-context-menu.ps1\"", StringComparison.Ordinal), "expanded script path: " + expanded);

        var script = File.ReadAllText(Path.Combine(RepoRoot102(), "installer", "uninstall-context-menu.ps1"));
        True(script.Contains("[string]$InstallFolder", StringComparison.Ordinal), "script accepts -InstallFolder");
        True(script.Contains("[switch]$DryRun", StringComparison.Ordinal), "script keeps -DryRun");
        True(script.Contains("$PSBoundParameters.ContainsKey('InstallFolder')", StringComparison.Ordinal), "manual no-argument use stays compatible");
        True(script.Contains("[IO.Path]::GetFullPath(", StringComparison.Ordinal), "script normalizes the folder");
        True(script.Contains(".IndexOf($exe, [StringComparison]::OrdinalIgnoreCase) -ge 0", StringComparison.Ordinal), "literal IndexOf match");
        True(!script.Contains("-like", StringComparison.Ordinal), "no -like wildcard match");
        True(!script.Contains("-match", StringComparison.Ordinal), "no -match regex");
        foreach (var key in new[] { @"Software\Classes\SystemFileAssociations\.gguf\shell\BrainScan", @"Software\Classes\Directory\shell\BrainScan", @"Software\Classes\Directory\Background\shell\BrainScan" })
            True(script.Contains("'" + key + "'", StringComparison.Ordinal), "SID Software\\Classes key " + key);
        foreach (var key in new[] { @"'SystemFileAssociations\.gguf\shell\BrainScan'", @"'Directory\shell\BrainScan'", @"'Directory\Background\shell\BrainScan'" })
            True(script.Contains(key, StringComparison.Ordinal), "_Classes key " + key);
        True(script.Contains("EndsWith('_Classes')", StringComparison.Ordinal), "_Classes hives handled");
        True(!script.Contains("EndsWith('_Classes')) { continue }", StringComparison.Ordinal), "_Classes hives not skipped");
        True(script.Contains("Registry::HKEY_CURRENT_USER\\", StringComparison.Ordinal), "HKCU checked");
        True(script.Contains("[string]::IsNullOrWhiteSpace($raw)", StringComparison.Ordinal), "empty install folder removes nothing");

        if (!OperatingSystem.IsWindows()) return;
        var scriptPath = Path.Combine(RepoRoot102(), "installer", "uninstall-context-menu.ps1");
        var parser = "$errs = $null; $tokens = $null; [void][System.Management.Automation.Language.Parser]::ParseFile($env:BRAINSCAN_MSI_SCRIPT, [ref]$tokens, [ref]$errs); if (@($errs).Count -gt 0) { exit 1 }; Write-Output 'PARSE_OK'; exit 0";
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(parser)),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.Environment["BRAINSCAN_MSI_SCRIPT"] = scriptPath;
        using (var proc = Process.Start(psi) ?? throw new Exception("powershell did not start"))
        {
            var o = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();
            True(proc.ExitCode == 0 && o.Contains("PARSE_OK", StringComparison.Ordinal), "uninstall script parses");
        }

        // Apostrophe path with trailing "\." like the MSI passes: exit 0, empty stderr.
        var run = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + scriptPath + "\" -InstallFolder \"C:\\Tools\\Jus's\\BrainScan\\.\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var rp = Process.Start(run) ?? throw new Exception("powershell did not start");
        var stdout = rp.StandardOutput.ReadToEnd();
        var stderr = rp.StandardError.ReadToEnd();
        rp.WaitForExit();
        True(rp.ExitCode == 0, "apostrophe dry run exit " + rp.ExitCode + ": " + stdout + stderr);
        True(stderr.Trim().Length == 0, "apostrophe dry run stderr: " + stderr);
        True(stdout.Contains(@"C:\Tools\Jus's\BrainScan\brainscan.exe", StringComparison.Ordinal), "apostrophe path normalized: " + stdout);
    }

    // Red Team: Linux symlinked .gguf (Hugging Face Hub cache layout) reports the target file size, not the link text.
    public static void RedTeam102_SymlinkedGgufUsesTargetLength()
    {
        var dir = Dir("redteam102-symlink");
        var blobs = Path.Combine(dir, "blobs");
        var snaps = Path.Combine(dir, "snapshots", "0123456789abcdef");
        Directory.CreateDirectory(blobs);
        Directory.CreateDirectory(snaps);
        var target = Path.Combine(blobs, "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08");
        var bytes = Fixtures.Good().Build();
        File.WriteAllBytes(target, bytes);
        var link = Path.Combine(snaps, "model-Q8_0.gguf");
        if (File.Exists(link) || new FileInfo(link).LinkTarget is not null) File.Delete(link);
        try
        {
            File.CreateSymbolicLink(link, Path.Combine("..", "..", "blobs", Path.GetFileName(target)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!OperatingSystem.IsWindows()) throw new Exception("symlink creation failed on Linux: " + ex.Message);
            Console.WriteLine("NOTE  symlink privilege not available on this Windows machine; symlink check skipped here");
            return;
        }
        var direct = HealthScanner.Scan(target);
        var viaLink = HealthScanner.Scan(link);
        Eq(Verdict.Good, direct.Verdict, "target verdict: " + string.Join(" | ", direct.Findings.Select(f => f.Code)));
        Eq(Verdict.Good, viaLink.Verdict, "symlink verdict: " + string.Join(" | ", viaLink.Findings.Select(f => f.Code + ":" + f.Message)));
        True(viaLink.Files.Count == 1, "one file report");
        Eq((long)bytes.Length, viaLink.Files[0].Length, "symlink reports target length");
        Eq(direct.Files[0].Length, viaLink.Files[0].Length, "same length as target");
        True(!viaLink.Findings.Any(f => f.Code == "truncated"), "no false truncated finding");
        Eq((long)bytes.Length, HealthScanner.ModelFileLength(link), "ModelFileLength follows symlink");
    }

    // Red Team: label-actual uses the same blk.* preference as Check 6, so Unsloth UD dynamic quants do not warn.
    public static void RedTeam102_LabelActualPrefersBlockWeights()
    {
        var w = Tiny();
        w.Kv.RemoveAll(k => k.Key == "general.file_type");
        w.U32("general.file_type", 17);
        w.Kv.RemoveAll(k => k.Key == "general.name");
        w.Str("general.name", "synthetic-Q5_K_M");
        w.Tensors.RemoveAll(t => t.Name.StartsWith("blk.", StringComparison.Ordinal) || t.Name == "token_embd.weight");
        w.Add("blk.0.ffn_gate_exps.weight", GgmlTypes.Q5_K, new ulong[] { 256, 64 }, new byte[176 * 64]);
        w.Add("per_layer_token_embd.weight", GgmlTypes.Q5_1, new ulong[] { 32, 65536 }, new byte[24 * 65536]);
        var path = SaveTiny("redteam102-ud", "synthetic-Q5_K_M.gguf", w);
        var scan = HealthScanner.Scan(path);
        HasNot(scan, "label-actual");
        var label = One(RunCheck(path, Opt()), "label");
        True(label.Status == CheckStatus.Good, "Check 6 good: " + label.Status + " " + label.Reason);

        // A real mismatch in the block weights is still flagged.
        var bad = Tiny();
        bad.Kv.RemoveAll(k => k.Key == "general.file_type");
        bad.U32("general.file_type", 17);
        bad.Tensors.RemoveAll(t => t.Name.StartsWith("blk.", StringComparison.Ordinal));
        bad.Add("blk.0.ffn_gate_exps.weight", GgmlTypes.Q8_0, new ulong[] { 32, 256 }, new byte[34 * 256]);
        var badScan = HealthScanner.Scan(SaveTiny("redteam102-mismatch", "synthetic-Q5_K_M.gguf", bad));
        Has(badScan, "label-actual", Severity.Warning);
    }
}
