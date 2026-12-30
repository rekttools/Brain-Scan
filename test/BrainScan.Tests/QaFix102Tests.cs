using BrainScan.Cli;
using BrainScan.Core;
using System.Text.Json;

namespace BrainScan.Tests;

public static partial class Tests
{
    private static string FixturePath102(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "test", "fixtures"))) dir = dir.Parent;
        if (dir is null) throw new Exception("fixtures not found");
        return Path.Combine(dir.FullName, "test", "fixtures", name);
    }

    private static string RepoRoot102()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "installer", "msi", "BrainScan.wxs"))) dir = dir.Parent;
        if (dir is null) throw new Exception("repo root not found");
        return dir.FullName;
    }

    // M2: a requested load test that cannot reach Ollama is not GOOD, and the error text is not repeated.
    public static void QaFix102_M2_LoadTestUnreachableIsNotGood()
    {
        var path = SaveTiny("qafix102-m2");
        var down = new FakeOllama { PsOk = false };
        var o = Opt(down);
        o.LoadTest = true;
        o.OllamaModel = "demo";
        var report = RunCheck(path, o);
        var load = One(report, "load");
        True(load.Status != CheckStatus.Good, "Will it load must not be GOOD: " + load.Status + " " + load.Reason);
        True(report.Overall != CheckStatus.Good, "Overall must not be GOOD: " + report.Overall);
        True(CheckReportWriter.ExitCode(report) != 0, "exit code must not be 0");
        var text = load.Reason + " " + string.Join(" ", load.Details);
        int first = text.IndexOf("Couldn't reach Ollama", StringComparison.Ordinal);
        if (first >= 0)
            True(text.IndexOf("Couldn't reach Ollama", first + 1, StringComparison.Ordinal) < 0, "duplicated unreachable text: " + text);

        var (code, stdout, _) = CheckCli(new FakeOllama { PsOk = false }, null, "check", path, "--load-test", "--ollama-model", "demo", "--no-ledger");
        True(code != 0, "CLI exit " + code);
        True(!stdout.Contains("Overall: GOOD", StringComparison.Ordinal), stdout);
    }

    // M3: requested prompt tests that cannot run do not leave Overall GOOD.
    public static void QaFix102_M3_PromptTestsThatCannotRunAreNotGood()
    {
        var path = SaveTiny("qafix102-m3");
        var noName = Opt(new FakeOllama());
        noName.PromptTests = "full";
        var r1 = RunCheck(path, noName);
        True(r1.Overall != CheckStatus.Good, "no model name: Overall " + r1.Overall);
        True(CheckReportWriter.ExitCode(r1) != 0, "no model name exit");

        var down = new FakeOllama { OnGenerate = _ => new OllamaGenerateResult { Error = "down" } };
        var o = Opt(down);
        o.PromptTests = "full";
        o.OllamaModel = "demo";
        var r2 = RunCheck(path, o);
        True(r2.Overall != CheckStatus.Good, "unreachable: Overall " + r2.Overall);
        True(CheckReportWriter.ExitCode(r2) != 0, "unreachable exit");

        var (code, stdout, _) = CheckCli(new FakeOllama(), null, "check", path, "--prompt-tests", "--no-ledger");
        True(code != 0, "CLI exit " + code);
        True(!stdout.Contains("Overall: GOOD", StringComparison.Ordinal), stdout);
    }

    // M4: a missing split part means Will it load is not GOOD.
    public static void QaFix102_M4_MissingSplitPartLoadIsNotGood()
    {
        var dir = Dir("qafix102-m4");
        var part1 = Path.Combine(dir, "synthetic-Q8_0-00001-of-00002.gguf");
        File.Copy(FixturePath102("synthetic-Q8_0-00001-of-00002.gguf"), part1, overwrite: true);
        var report = RunCheck(part1, Opt());
        var load = One(report, "load");
        True(load.Status != CheckStatus.Good, "Will it load must not be GOOD: " + load.Status + " " + load.Reason);
        Eq(CheckStatus.Bad, report.Overall, "Overall stays BAD");
    }

    // L3: brainscan help --no-ledger prints help.
    public static void QaFix102_L3_HelpAcceptsNoLedger()
    {
        var (code, stdout, stderr) = Cli("help", "--no-ledger");
        Eq(0, code, stderr);
        var (helpCode, help, _) = Cli("--help");
        Eq(0, helpCode, "help");
        Eq(help, stdout, "help --no-ledger matches --help");
    }

    // L4: the Read column counts each file byte once even when the file is hashed.
    public static void QaFix102_L4_ReadColumnDoesNotDoubleWhenHashing()
    {
        var dir = Dir("qafix102-l4");
        var path = Path.Combine(dir, "good-mixed-Q8_0.gguf");
        File.Copy(FixturePath102("good-mixed-Q8_0.gguf"), path, overwrite: true);
        long size = new FileInfo(path).Length;
        var plain = HealthScanner.Scan(path, new ScanOptions());
        var hashed = HealthScanner.Scan(path, new ScanOptions { HashFiles = true });
        True(plain.BytesRead <= size, "plain bytes_read " + plain.BytesRead + " > " + size);
        True(hashed.BytesRead <= size, "hashed bytes_read " + hashed.BytesRead + " > " + size);
        Eq(plain.BytesRead, hashed.BytesRead, "hashing must not add to bytes_read");
        True(hashed.BytesHashed == size, "hashed bytes " + hashed.BytesHashed);
        var (code, stdout, stderr) = Cli(path, "--sha256", "--json", "--no-ledger");
        True(code == 0 || code == 1, stderr);
        using var doc = JsonDocument.Parse(stdout);
        long read = doc.RootElement.GetProperty("models")[0].GetProperty("bytes_read").GetInt64();
        True(read <= size, "json bytes_read " + read + " > " + size);
    }

    // M5: the MSI removes registered context-menu entries before it removes its files, and not during an upgrade.
    public static void QaFix102_M5_MsiUninstallRemovesContextMenuBeforeFiles()
    {
        var root = RepoRoot102();
        var wxs = File.ReadAllText(Path.Combine(root, "installer", "msi", "BrainScan.wxs"));
        True(wxs.Contains("Id=\"RemoveBrainScanContextMenu\"", StringComparison.Ordinal), "custom action present");
        True(wxs.Contains("<Custom Action=\"RemoveBrainScanContextMenu\" Before=\"RemoveFiles\"", StringComparison.Ordinal), "runs before RemoveFiles");
        True(wxs.Contains("NOT UPGRADINGPRODUCTCODE", StringComparison.Ordinal), "skipped during upgrade");
        foreach (var key in new[] { @"SystemFileAssociations\.gguf\shell\BrainScan", @"Directory\shell\BrainScan", @"Directory\Background\shell\BrainScan" })
            True(wxs.Contains(key, StringComparison.Ordinal) || File.ReadAllText(Path.Combine(root, "installer", "uninstall-context-menu.ps1")).Contains(key, StringComparison.Ordinal), "removes " + key);
        var build = File.ReadAllText(Path.Combine(root, "installer", "build-msi.ps1"));
        True(build.Contains("RemoveBrainScanContextMenu must run before RemoveFiles", StringComparison.Ordinal), "build verifies ordering");
    }

    // L1: Windows-only tests are skipped on Linux by the runner.
    public static void QaFix102_L1_WindowsOnlyTestsSkippedOnLinux()
    {
        var runner = File.ReadAllText(Path.Combine(RepoRoot102(), "test", "BrainScan.Tests", "Program.cs"));
        True(runner.Contains("!OperatingSystem.IsWindows()", StringComparison.Ordinal), "runner checks OS");
        True(runner.Contains("ContextMenu_DryRunPrintsValuesAndDoesNotWrite", StringComparison.Ordinal), "dry-run test listed");
        True(runner.Contains("Regression029_RT13_RT14_ContextMenuCommands", StringComparison.Ordinal), "RT13 test listed");
        True(runner.Contains("SKIP", StringComparison.Ordinal), "prints SKIP");
    }
}

