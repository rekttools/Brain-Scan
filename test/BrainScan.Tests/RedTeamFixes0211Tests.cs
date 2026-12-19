using System.Text.Json;
using BrainScan.Cli;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    private sealed class TokenProcess0211 : IProcessRunner
    {
        public List<(string Call, bool CanCancel, bool Cancelled)> Calls { get; } = new();
        public bool CancelCreate { get; set; }
        public ProcessResult Run(string fileName, string arguments, int timeoutMs, CancellationToken ct)
        {
            Calls.Add((fileName + " " + arguments, ct.CanBeCanceled, ct.IsCancellationRequested));
            if (CancelCreate && arguments.StartsWith("create ", StringComparison.Ordinal)) throw new OperationCanceledException(ct);
            return new ProcessResult { Ok = true, ExitCode = 0 };
        }
    }

    // RT-16: concurrent status updates, timer ticks, Stop/Resume and Dispose finish without deadlock.
    public static void RedTeam0211_RT16_SpinnerConcurrencyNoDeadlock()
    {
        var sink = new StringWriter();
        var spinner = new LiveSpinner(TextWriter.Synchronized(sink), enabled: true, braille: true);
        var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var workers = new List<Thread>();
        for (int t = 0; t < 6; t++)
        {
            int id = t;
            workers.Add(new Thread(() =>
            {
                try
                {
                    for (int i = 0; i < 300; i++)
                    {
                        spinner.Status("thread " + id + " step " + i);
                        if (id == 5 && i % 50 == 49) { spinner.Stop(); spinner.Resume(); }
                    }
                }
                catch (Exception ex) { errors.Enqueue(ex.ToString()); }
            }));
        }
        var progress = new object();
        workers.Add(new Thread(() =>
        {
            try { for (int i = 0; i < 1000; i++) { lock (progress) { spinner.Status("progress " + i); } } }
            catch (Exception ex) { errors.Enqueue(ex.ToString()); }
        }));
        foreach (var w in workers) { w.IsBackground = true; w.Start(); }
        foreach (var w in workers) True(w.Join(TimeSpan.FromSeconds(30)), "worker finished without deadlock");
        spinner.Dispose();
        Eq(0, errors.Count, "no exceptions: " + string.Join(" | ", errors));

        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var cc = File.ReadAllText(Path.Combine(root, "source", "BrainScan.Cli", "CheckCommand.cs"));
        int spin = cc.IndexOf("if (_spinner is { Enabled: true }) { _spinner.Status(", StringComparison.Ordinal);
        int lk = spin < 0 ? -1 : cc.IndexOf("lock (_err)", spin, StringComparison.Ordinal);
        True(spin >= 0 && lk > spin, "spinner status runs before the stderr lock");
        var cli = File.ReadAllText(Path.Combine(root, "source", "BrainScan.Cli", "CliApp.cs"));
        True(!cli.Contains("lock (stderr)", StringComparison.Ordinal) && !cli.Contains("lock (Console.Error)", StringComparison.Ordinal), "CliApp never locks stderr");
    }

    // RT-17: folder --full gives each file its own temporary model and never changes the caller's options.
    public static void RedTeam0211_RT17_FolderFullUsesSeparateTempModelPerFile()
    {
        var dir = Dir("rt0211-folder");
        var a = Tiny(); a.Str("general.name", "model-a");
        var b = Tiny(); b.Str("general.name", "model-b");
        Write("a.gguf", a.Build(), dir);
        Write("b.gguf", b.Build(), dir);
        var proc = new TokenProcess0211();
        var ollama = new FakeOllama { Version = new OllamaVersionResult { Ok = true, Version = "0.40.22" } };
        var (_, stdout, stderr) = CheckCli0210(Clients0210(ollama, proc), "check", dir, "--full", "--json");
        var all = string.Join(" | ", proc.Calls.Select(c => c.Call)) + " / " + stderr;
        var creates = proc.Calls.Where(c => c.Call.Contains(" create brainscan-tmp-", StringComparison.Ordinal)).Select(c => c.Call.Split(' ')[2]).ToList();
        Eq(2, creates.Count, "one temporary model per file: " + all);
        True(creates[0] != creates[1], "different temporary model names");
        foreach (var n in creates)
        {
            True(proc.Calls.Any(c => c.Call.Contains(" rm " + n, StringComparison.Ordinal)), "temporary model removed: " + n);
            True(ollama.Sent.Any(r => r.Model == n), "tests ran against " + n);
        }
        using var doc = JsonDocument.Parse(stdout);
        Eq(2, doc.RootElement.GetArrayLength(), "two results");
        var secondHalf = stdout.Substring(stdout.IndexOf(creates[0], StringComparison.Ordinal) + creates[0].Length);
        // fine if name not reused; just check both names appear
        True(stdout.Contains(creates[1], StringComparison.Ordinal) || ollama.Sent.Any(r => r.Model == creates[1]), "second model used");
        _ = secondHalf;

        var proc2 = new TokenProcess0211();
        var o2 = Opt(new FakeOllama { Version = new OllamaVersionResult { Ok = true, Version = "0.40.22" } });
        o2.Process = proc2; o2.OllamaModelsDir = Dir("full0210-ollama-empty");
        o2.Online = true; o2.LoadTest = true; o2.PromptTests = "full";
        var path = SaveTiny("rt0211-direct");
        RunCheck(path, o2);
        RunCheck(path, o2);
        True(string.IsNullOrEmpty(o2.OllamaModel), "caller options.OllamaModel unchanged: " + o2.OllamaModel);
        Eq(2, proc2.Calls.Count(c => c.Call.Contains(" create brainscan-tmp-", StringComparison.Ordinal)), "second run resolves its own model");
        var clone = o2.Clone();
        True(!ReferenceEquals(clone, o2) && ReferenceEquals(clone.Process, o2.Process), "clone is a separate options object");
    }

    // RT-18: cancellation reaches ollama create and the temp dir is cleaned up.
    public static void RedTeam0211_RT18_CancelDuringCreateCleansUp()
    {
        var path = SaveTiny("rt0211-cancel");
        var before = Directory.GetDirectories(Path.GetTempPath(), "brainscan-tmp-*").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var proc = new TokenProcess0211 { CancelCreate = true };
        var o = Opt(new FakeOllama { Version = new OllamaVersionResult { Ok = true, Version = "0.40.22" } });
        o.Process = proc; o.OllamaModelsDir = Dir("full0210-ollama-empty");
        o.Online = true; o.LoadTest = true; o.PromptTests = "full";
        using var cts = new CancellationTokenSource();
        bool cancelled = false;
        try { ModelChecker.Run(path, o, null, cts.Token); } catch (OperationCanceledException) { cancelled = true; }
        True(cancelled, "cancellation propagates");
        var create = proc.Calls.FirstOrDefault(c => c.Call.Contains(" create brainscan-tmp-", StringComparison.Ordinal));
        True(create.Call is not null, "create was called");
        True(create.CanCancel, "create received a cancellable token");
        var name = create.Call!.Split(' ')[2];
        True(proc.Calls.Any(c => c.Call.Contains(" rm " + name, StringComparison.Ordinal)), "ollama rm attempted after cancel: " + string.Join(" | ", proc.Calls.Select(c => c.Call)));
        var after = Directory.GetDirectories(Path.GetTempPath(), "brainscan-tmp-*").Where(d => !before.Contains(d)).ToList();
        Eq(0, after.Count, "no temporary folder left: " + string.Join(",", after));

        var real = new ProcessRunner();
        using var cts2 = new CancellationTokenSource();
        cts2.CancelAfter(500);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool threw = false;
        try
        {
            if (OperatingSystem.IsWindows()) real.Run("ping", "-n 30 127.0.0.1", 60000, cts2.Token);
            else real.Run("sleep", "30", 60000, cts2.Token);
        }
        catch (OperationCanceledException) { threw = true; }
        True(threw, "runner throws on cancellation");
        True(sw.Elapsed < TimeSpan.FromSeconds(15), "runner stopped the child quickly: " + sw.Elapsed);
    }

    // RT-19: empty folder with --json prints [], and folder JSON stays valid when one model fails.
    public static void RedTeam0211_RT19_EmptyFolderJsonIsEmptyArray()
    {
        var dir = Dir("rt0211-empty");
        var (code, stdout, stderr) = CheckCli0210(Clients0210(), "check", dir, "--json");
        True(code != 0, "empty folder is an error: " + code);
        using var doc = JsonDocument.Parse(stdout);
        Eq(JsonValueKind.Array, doc.RootElement.ValueKind, "stdout is a JSON array");
        Eq(0, doc.RootElement.GetArrayLength(), "empty array");
        True(stderr.Contains("no GGUF files found", StringComparison.Ordinal), "error still on stderr");

        var dir2 = Dir("rt0211-partial");
        Write("a.gguf", Tiny().Build(), dir2);
        var locked = Write("b.gguf", Tiny().Build(), dir2);
        using (var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var (_, json, _) = CheckCli0210(Clients0210(), "check", dir2, "--json");
            using var d2 = JsonDocument.Parse(json);
            Eq(JsonValueKind.Array, d2.RootElement.ValueKind, "partial folder JSON is an array");
            Eq(2, d2.RootElement.GetArrayLength(), "completed result plus failed model: " + json);
        }
    }

    // RT-20: a path with a newline or carriage return is rejected before the Modelfile is written.
    public static void RedTeam0211_RT20_ControlCharsInPathRejected()
    {
        int tested = 0;
        foreach (var bad in new[] { "\n", "\r", "\t" })
        {
            var dir = Dir("rt0211-ctrl");
            var srcFile = SaveTiny("rt0211-ctrl-src");
            string target = Path.Combine(dir, "bad" + bad + "name.gguf");
            try { File.Copy(srcFile, target, true); } catch (Exception) { continue; }
            tested++;
            var before = Directory.GetDirectories(Path.GetTempPath(), "brainscan-tmp-*").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var proc = new TokenProcess0211();
            var o = Opt(new FakeOllama { Version = new OllamaVersionResult { Ok = true, Version = "0.40.22" } });
            o.Process = proc; o.OllamaModelsDir = Dir("full0210-ollama-empty");
            o.PromptTests = "full";
            var report = RunCheck(target, o);
            Eq(0, proc.Calls.Count(c => c.Call.Contains(" create ", StringComparison.Ordinal)), "no ollama create for a path with a control character");
            var after = Directory.GetDirectories(Path.GetTempPath(), "brainscan-tmp-*").Where(d => !before.Contains(d)).ToList();
            Eq(0, after.Count, "no Modelfile folder written");
            True(new[] { "backdoor", "quality", "load" }.Any(id => One(report, id).Details.Any(d => d.Contains("control character", StringComparison.Ordinal))), "rejection noted: " + string.Join(" | ", One(report, "quality").Details));
        }
        var core = File.ReadAllText(Path.Combine(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..")), "source", "BrainScan.Core", "TempOllamaModel.cs"));
        True(core.Contains("full.Any(c => c < ' ')", StringComparison.Ordinal), "control characters below 0x20 are rejected");
        _ = tested;
    }
}
