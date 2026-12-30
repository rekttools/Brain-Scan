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
        True(exe.Contains("[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey", StringComparison.Ordinal), "also checks HKCU Software\\Classes");
        True(exe.Contains("$folder.Length -gt 0", StringComparison.Ordinal), "never deletes when the install folder is unknown");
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
