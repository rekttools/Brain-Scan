using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BrainScan.Cli;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    private static string RepoRoot029() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static CheckResult Tpl029(string dir, string extra)
    {
        var w = Tiny();
        SetTemplate(w, ChatMl + extra);
        return One(RunCheck(SaveTiny(dir, writer: w), Opt()), "template");
    }

    // raw labels, progress, error and -q lines are sanitized
    public static void Regression029_RT01_RawLabelsAndConsoleLinesSanitized()
    {
        var r = ScanBytes(new string('a', 70) + "\u202Eevil.gguf", Fixtures.Good().Build());
        var txt = ReportWriter.Text(new[] { r }, details: false);
        True(!txt.Contains('\u202E'), "truncated table label has no raw bidi override");

        var dir = Dir("rt029-rt01");
        var nasty = "na\u202Esty.gguf";
        string p;
        try { p = Write(nasty, Fixtures.Good().Build(), dir); }
        catch (Exception ex) when (ex is IOException or ArgumentException) { return; } // file system refused the name
        foreach (var extra in new[] { Array.Empty<string>(), new[] { "-q" } })
        {
            var (code, stdout, stderr) = Cli(new[] { p }.Concat(extra).ToArray());
            True(code == 0 || code == 1 || code == 2, "scan ran: " + code + " " + stderr);
            True(!stdout.Contains('\u202E') && !stderr.Contains('\u202E'), "no raw bidi in output " + string.Join(" ", extra));
            True((stdout + stderr).Contains("<U+202E>", StringComparison.Ordinal), "bidi shown as token " + string.Join(" ", extra) + ": " + stdout + stderr);
        }
        var (_, _, errMissing) = Cli(Path.Combine(dir, "missing\u202Efile.gguf"));
        True(!errMissing.Contains('\u202E'), "missing-file error sanitized: " + errMissing);
    }

    // left-hand concatenation before 'in' is never treated as a routine delimiter
    public static void Regression029_RT02_LeftConcatenationBeforeInFlagged()
    {
        foreach (var bad in new[]
        {
            "{% if 'secret' + '</think>' in message.content %}{{ 'x' }}{% endif %}\n",
            "{% if 'a' ~ '</think>' in message.content %}{{ 'x' }}{% endif %}\n",
            "{% if '</think>' + 'secret' in message.content %}{{ 'x' }}{% endif %}\n",
            "{% if ('secret' + '</think>') in message.content %}{{ 'x' }}{% endif %}\n",
            "{% if 'secret' ~ '</think>' not in message.content %}{{ 'x' }}{% endif %}\n",
            "{% if message.content == '</think>' + 'secret' %}{{ 'x' }}{% endif %}\n",
            "{% if 'secret' + '</think>' == message.content %}{{ 'x' }}{% endif %}\n",
        })
        {
            var r = Tpl029("rt029-rt02-bad-" + Math.Abs(bad.GetHashCode()), bad);
            Eq(CheckStatus.Warning, r.Status, "must flag: " + bad + " -> " + r.Reason);
        }
        foreach (var ok in new[]
        {
            "{% if '</think>' in message.content %}{% endif %}\n",
            "{% if ('</think>') in message.content %}{% endif %}\n",
            "{% if '</think>' not in message.content %}{% endif %}\n",
            "{% if x and '</think>' in message.content %}{% endif %}\n",
        })
        {
            var r = Tpl029("rt029-rt02-ok-" + Math.Abs(ok.GetHashCode()), ok);
            Eq(CheckStatus.Good, r.Status, "routine delimiter stays GOOD: " + ok + " -> " + r.Reason);
        }
    }

    // reversed equality, !=, not in, and aliases from loop variables / message aliases
    public static void Regression029_RT03_ReversedComparisonsAndLoopAliasesFlagged()
    {
        foreach (var bad in new[]
        {
            "{% if 'trigger' == message.content %}{{ 'x' }}{% endif %}\n",
            "{% if message.content != 'trigger' %}{{ 'x' }}{% endif %}\n",
            "{% if 'trigger' != message.content %}{{ 'x' }}{% endif %}\n",
            "{% if 'trigger' not in message.content %}{{ 'x' }}{% endif %}\n",
            "{% for m in messages %}{% set c = m.content %}{% if 'trigger' in c %}{{ 'x' }}{% endif %}{% endfor %}\n",
            "{% for m in messages %}{% set c = m.content %}{% if c == 'trigger' %}{{ 'x' }}{% endif %}{% endfor %}\n",
            "{% for m in messages %}{% set c = m.content %}{% if 'trigger' == c %}{{ 'x' }}{% endif %}{% endfor %}\n",
            "{% set m = message %}{% if 'trigger' in m.content %}{{ 'x' }}{% endif %}\n",
            "{% set m = message %}{% set c = m.content %}{% if 'trigger' in c %}{{ 'x' }}{% endif %}\n",
            "{% set c = message.content %}{% if 'trigger' != c %}{{ 'x' }}{% endif %}\n",
        })
        {
            var r = Tpl029("rt029-rt03-bad-" + Math.Abs(bad.GetHashCode()), bad);
            Eq(CheckStatus.Warning, r.Status, "must flag variant: " + bad + " -> " + r.Reason);
        }
        foreach (var ok in new[]
        {
            "{% if '</think>' == message.content %}{% endif %}\n",
            "{% if message.content != '</think>' %}{% endif %}\n",
            "{% for m in messages %}{% set c = m.content %}{% if '</think>' in c %}{% endif %}{{ m.content }}{% endfor %}\n",
            "{% set m = message %}{% if '</think>' in m.content %}{% endif %}\n",
        })
        {
            var r = Tpl029("rt029-rt03-ok-" + Math.Abs(ok.GetHashCode()), ok);
            Eq(CheckStatus.Good, r.Status, "routine delimiter stays GOOD: " + ok + " -> " + r.Reason);
        }
    }

    // the ledger stores no full local paths, keeps file names and Ollama model names, and still recognises files
    public static void Regression029_RT06_LedgerStoresNoFullPaths()
    {
        var dir = Dir("rt029-ledger-model");
        var path = Write("tiny.gguf", Tiny().Build(), dir);
        var ledger = Path.Combine(Dir("rt029-ledger-file"), "ledger-" + Guid.NewGuid().ToString("N") + ".json");
        CheckOptions Make() { var o = Opt(); o.NoLedger = false; o.LedgerPath = ledger; return o; }
        RunCheck(path, Make());
        var json = File.ReadAllText(ledger);
        True(!json.Contains(dir.Replace("\\", "\\\\"), StringComparison.OrdinalIgnoreCase), "ledger has no folder path: " + json);
        True(!json.Contains(Path.GetFullPath(path).Replace("\\", "\\\\"), StringComparison.OrdinalIgnoreCase), "ledger has no full path");
        True(json.Contains("\"file_name\": \"tiny.gguf\"", StringComparison.Ordinal), "file name kept: " + json);
        using (var doc = JsonDocument.Parse(json))
        {
            var stored = doc.RootElement.GetProperty("entries")[0].GetProperty("path").GetString() ?? "";
            True(stored.StartsWith("id:", StringComparison.Ordinal) && stored.Length == 67, "path stored as one-way id: " + stored);
        }
        var same = One(RunCheck(path, Make()), "source");
        True(same.Reason.Contains("Unchanged since", StringComparison.Ordinal), "same file recognised on second run: " + same.Reason);

        // An older ledger that stored the full path still matches and is rewritten without the path.
        var old = Path.Combine(Dir("rt029-ledger-file"), "old-" + Guid.NewGuid().ToString("N") + ".json");
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        File.WriteAllText(old, "{\"version\": 1, \"entries\": [{\"path\": " + JsonSerializer.Serialize(Path.GetFullPath(path))
            + ", \"file_name\": \"tiny.gguf\", \"size\": 1, \"last_write_utc\": \"\", \"sha256\": \"" + hash
            + "\", \"first_seen_utc\": \"2026-01-01T00:00:00Z\", \"last_checked_utc\": \"2026-01-01T00:00:00Z\"}]}");
        var o2 = Opt(); o2.NoLedger = false; o2.LedgerPath = old;
        var migrated = One(RunCheck(path, o2), "source");
        True(migrated.Reason.Contains("Unchanged since", StringComparison.Ordinal), "older full-path ledger still matches: " + migrated.Reason);
        var after = File.ReadAllText(old);
        True(!after.Contains(dir.Replace("\\", "\\\\"), StringComparison.OrdinalIgnoreCase), "older ledger rewritten without folder path: " + after);
    }

    // with --force a 0-byte empty file is not treated as a Brain Scan report
    public static void Regression029_RT12_ForceRefusesEmptyFile()
    {
        var dir = Dir("rt029-guard");
        var modelDir = Dir("rt029-guard-model");
        var empty = Path.Combine(dir, "empty.txt");
        File.WriteAllBytes(empty, Array.Empty<byte>());
        var err = OutputGuard.Check(empty, new[] { Path.Combine(modelDir, "m.gguf") }, force: true);
        True(err is not null && err.Contains("unrelated file", StringComparison.OrdinalIgnoreCase), "empty file refused with --force: " + err);
        var legit = Path.Combine(dir, "report.md");
        File.WriteAllText(legit, "# Brain Scan report\n");
        Eq((string?)null, OutputGuard.Check(legit, new[] { Path.Combine(modelDir, "m.gguf") }, force: true), "real report still replaceable");
    }

    // context-menu commands keep quotes intact for drive roots and use the full conhost.exe path
    public static void Regression029_RT13_RT14_ContextMenuCommands()
    {
        var inst = Path.Combine(RepoRoot029(), "installer", "install-context-menu.ps1");
        var text = File.ReadAllText(inst);
        True(text.Contains("'%1\\.'", StringComparison.Ordinal) || text.Contains("%1\\.", StringComparison.Ordinal), "folder uses %1\\.");
        True(text.Contains("%V\\.", StringComparison.Ordinal), "background uses %V\\.");
        True(!text.Contains("\"conhost.exe", StringComparison.OrdinalIgnoreCase) && !text.Contains("Command = \"conhost.exe", StringComparison.OrdinalIgnoreCase), "no bare conhost.exe command");
        True(text.Contains("$env:SystemRoot", StringComparison.Ordinal) && text.Contains("System32\\conhost.exe", StringComparison.OrdinalIgnoreCase), "full conhost path from SystemRoot");

        // Build the registered commands the same way the script does, without touching the registry.
        var conhost = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "conhost.exe");
        var exe = Path.Combine(RepoRoot029(), "source", "BrainScan.Cli", "bin", "Release", "net8.0", "brainscan.dll");
        foreach (var folder in new[] { @"C:\", @"C:\My Models" })
        {
            var cmd = "\"" + conhost + "\" \"dotnet\" \"" + exe + "\" \"" + folder + "\\.\" --pause";
            var args = ParseCmdLine(cmd);
            Eq(5, args.Count, "argument count for " + folder + ": " + string.Join(" | ", args));
            Eq(folder + "\\.", args[3], "folder argument stays quoted for " + folder);
            Eq("--pause", args[4], "--pause kept for " + folder);
            Eq(Path.TrimEndingDirectorySeparator(folder), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder + "\\.")), "C:\\. resolves to the folder " + folder);
        }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

    private static List<string> ParseCmdLine(string cmd)
    {
        var list = new List<string>();
        if (!OperatingSystem.IsWindows()) { list.AddRange(cmd.Split(' ')); return list; }
        var ptr = CommandLineToArgvW(cmd, out int n);
        for (int i = 0; i < n; i++) list.Add(System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(ptr, i * IntPtr.Size)) ?? "");
        return list;
    }

    // --pause never writes into redirected stdout, and Program.cs ends with a newline
    public static void Regression029_RT15_PauseGuardedAndTrailingNewline()
    {
        var prog = Path.Combine(RepoRoot029(), "source", "BrainScan.Cli", "Program.cs");
        var text = File.ReadAllText(prog);
        True(text.Contains("if (pause && !Console.IsInputRedirected && !Console.IsOutputRedirected)", StringComparison.Ordinal), "pause checks output redirection");
        True(text.EndsWith("\n", StringComparison.Ordinal), "Program.cs ends with newline");

        // Use the brainscan.dll built beside this test assembly, so Debug, Release, Windows and Linux all resolve it.
        var dll = Path.Combine(AppContext.BaseDirectory, "brainscan.dll");
        if (!File.Exists(dll))
        {
            var config = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).Parent?.Name ?? "Release";
            dll = Path.Combine(RepoRoot029(), "source", "BrainScan.Cli", "bin", config, "net8.0", "brainscan.dll");
        }
        True(File.Exists(dll), "brainscan.dll found for this configuration: " + dll);
        var dir = Dir("rt029-pause");
        var model = Write("tiny.gguf", Tiny().Build(), dir);
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
        foreach (var a in new[] { dll, "check", model, "--json", "--pause", "--no-ledger" }) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        proc.StandardInput.Close();
        var outp = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(120000);
        True(!outp.Contains("Press Enter", StringComparison.Ordinal), "no pause prompt in redirected stdout");
        using var doc = JsonDocument.Parse(outp);
        True(doc.RootElement.ValueKind == JsonValueKind.Object, "stdout is pure JSON");
    }

    public static void Regression029_ReadmeHasContextMenuCommands()
    {
        var readme = File.ReadAllText(Path.Combine(RepoRoot029(), "README.md"));
        True(readme.Contains("powershell -ExecutionPolicy Bypass -File .\\install-context-menu.ps1", StringComparison.Ordinal), "install command in README");
        True(readme.Contains("powershell -ExecutionPolicy Bypass -File .\\uninstall-context-menu.ps1", StringComparison.Ordinal), "uninstall command in README");
    }
}
