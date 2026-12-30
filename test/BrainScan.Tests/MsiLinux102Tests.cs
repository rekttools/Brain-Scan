using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace BrainScan.Tests;

public static partial class Tests
{
    // M5 round 2: the deferred EXE custom action gets the install folder from [INSTALLFOLDER], and cleans _Classes hives too.
    public static void QaFix102_M5_MsiUninstallPassesInstallFolderAndCleansClassesHives()
    {
        var wxs = File.ReadAllText(Path.Combine(RepoRoot102(), "installer", "msi", "BrainScan.wxs"));
        const string marker = "ExeCommand=\"";
        var start = wxs.IndexOf(marker, StringComparison.Ordinal);
        True(start >= 0, "ExeCommand present");
        start += marker.Length;
        var end = wxs.IndexOf("\"", start, StringComparison.Ordinal);
        True(end > start, "ExeCommand closed");
        var exe = wxs.Substring(start, end - start);
        True(!exe.Contains("[CustomActionData]", StringComparison.Ordinal), "ExeCommand must not rely on [CustomActionData]");
        True(exe.Contains("$folder = '[INSTALLFOLDER]'", StringComparison.Ordinal), "ExeCommand passes [INSTALLFOLDER] to $folder");
        True(!exe.Contains("EndsWith('_Classes')) { continue }", StringComparison.Ordinal), "hive loop does not skip _Classes hives");
        True(exe.Contains("EndsWith('_Classes')", StringComparison.Ordinal), "_Classes hives are recognized");
        True(exe.Contains("$classRels = @('SystemFileAssociations\\.gguf\\shell\\BrainScan','Directory\\shell\\BrainScan','Directory\\Background\\shell\\BrainScan')", StringComparison.Ordinal), "_Classes relative keys for all 3 entries");
        True(exe.Contains("'Software\\Classes\\SystemFileAssociations\\.gguf\\shell\\BrainScan'", StringComparison.Ordinal), "SID Software\\Classes key");
        True(exe.Contains("Registry::HKEY_CURRENT_USER", StringComparison.Ordinal), "also checks HKCU Software\\Classes");
        True(exe.Contains("if ($folder -and $folder.Trim())", StringComparison.Ordinal), "never deletes when the install folder is unknown");
    }

    // M5 bracket fix: Windows Installer formatted syntax would strip every [...] token in ExeCommand.
    public static void QaFix102_M5_MsiUninstallExeCommandBracketsAreOnlyInstallFolder()
    {
        var path = Path.Combine(RepoRoot102(), "installer", "msi", "BrainScan.wxs");
        var doc = XDocument.Load(path);
        var action = doc.Descendants().FirstOrDefault(e =>
            e.Name.LocalName == "CustomAction" &&
            string.Equals((string?)e.Attribute("Id"), "RemoveBrainScanContextMenu", StringComparison.Ordinal));
        if (action is null) throw new Exception("RemoveBrainScanContextMenu present");
        var exe = (string?)action.Attribute("ExeCommand") ?? "";
        True(exe.Length > 0, "ExeCommand present");
        True(exe.Contains("WindowsPowerShell\\v1.0\\powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"", StringComparison.Ordinal), "outer powershell -Command form");
        True(exe.Contains("$folder = '[INSTALLFOLDER]'", StringComparison.Ordinal), "[INSTALLFOLDER] present");
        var token = "[INSTALLFOLDER]";
        var count = 0;
        for (var from = 0; (from = exe.IndexOf(token, from, StringComparison.Ordinal)) >= 0; from += token.Length) count++;
        True(count == 1, "single [INSTALLFOLDER] token, found " + count);
        var without = exe.Replace(token, "");
        True(without.IndexOf('[') < 0 && without.IndexOf(']') < 0, "brackets remain after removing [INSTALLFOLDER]");

        var expanded = exe.Replace(token, @"C:\Program Files\Brain Scan\");
        expanded = Regex.Replace(expanded, @"\[[^\]]*\]", "");
        True(expanded.IndexOf('[') < 0 && expanded.IndexOf(']') < 0, "expanded command has no brackets");

        const string marker = "-Command \"";
        var start = expanded.IndexOf(marker, StringComparison.Ordinal);
        True(start >= 0, "expanded -Command present");
        start += marker.Length;
        True(expanded.EndsWith("\"", StringComparison.Ordinal), "expanded -Command closed");
        var payload = expanded.Substring(start, expanded.Length - start - 1);
        True(payload.Contains("$folder = 'C:\\Program Files\\Brain Scan\\'", StringComparison.Ordinal), "expanded folder assignment");
        True(payload.Contains("Registry::HKEY_CURRENT_USER", StringComparison.Ordinal), "expanded payload checks HKCU");
        True(payload.IndexOf('[') < 0 && payload.IndexOf(']') < 0, "expanded payload has no brackets");

        if (!OperatingSystem.IsWindows()) return;

        var parser = "$ProgressPreference = 'SilentlyContinue'\r\n" +
                     "$payload = $env:BRAINSCAN_MSI_CMD\r\n" +
                     "$tokens = $null\r\n" +
                     "$errs = $null\r\n" +
                     "[void][System.Management.Automation.Language.Parser]::ParseInput($payload, [ref]$tokens, [ref]$errs)\r\n" +
                     "$n = 0\r\n" +
                     "if ($null -ne $errs) { $n = @($errs).Count }\r\n" +
                     "if ($n -gt 0) { foreach ($e in @($errs)) { if ($null -ne $e) { Write-Output $e.ToString() } }; exit 1 }\r\n" +
                     "Write-Output 'PARSE_OK'\r\n" +
                     "exit 0\r\n";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(parser));
        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -NonInteractive -EncodedCommand " + encoded,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.Environment["BRAINSCAN_MSI_CMD"] = payload;
        using var process = Process.Start(startInfo) ?? throw new Exception("powershell did not start");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        True(process.ExitCode == 0 && stdout.Contains("PARSE_OK", StringComparison.Ordinal),
            "parser errors (" + process.ExitCode + "): " + stdout + stderr);
    }

    // L1 round 2: dotnet test runs the custom runner on Windows and Linux, and RT15 finds brainscan.dll for Debug or Release.
    public static void QaFix102_L1_DotnetTestIsCrossPlatform()
    {
        var root = RepoRoot102();
        var targets = File.ReadAllText(Path.Combine(root, "test", "BrainScan.Tests", "Directory.Build.targets"));
        True(targets.Contains("&quot;$(DOTNET_HOST_PATH)&quot; &quot;$(TargetPath)&quot;", StringComparison.Ordinal), "VSTest target runs the dotnet host on the test assembly");
        True(!targets.Contains("$(AssemblyName).exe", StringComparison.Ordinal), "VSTest target does not hardcode the .exe apphost");
        var rt = File.ReadAllText(Path.Combine(root, "test", "BrainScan.Tests", "RegressionTests029.cs"));
        var at = rt.IndexOf("public static void Regression029_RT15_PauseGuardedAndTrailingNewline()", StringComparison.Ordinal);
        True(at >= 0, "RT15 present");
        var next = rt.IndexOf("public static void", at + 10, StringComparison.Ordinal);
        var body = next > at ? rt.Substring(at, next - at) : rt.Substring(at);
        True(!body.Contains("\"Release\"", StringComparison.Ordinal) || body.Contains("?? \"Release\"", StringComparison.Ordinal), "RT15 does not hardcode the Release folder");
        True(!body.Contains("\"bin\", \"Release\"", StringComparison.Ordinal), "RT15 does not hardcode bin/Release");
        True(body.Contains("AppContext.BaseDirectory", StringComparison.Ordinal), "RT15 resolves brainscan.dll from the test output folder");
    }
}
