using System.Text.Json;
using BrainScan.Cli;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    private sealed class RecordingProcess0210 : IProcessRunner
    {
        public List<string> Calls { get; } = new();
        public bool CreateOk { get; set; } = true;
        public ProcessResult Run(string fileName, string arguments, int timeoutMs, CancellationToken ct)
        {
            Calls.Add(fileName + " " + arguments);
            if (arguments.StartsWith("create ", StringComparison.Ordinal))
                return CreateOk ? new ProcessResult { Ok = true, ExitCode = 0 } : new ProcessResult { Ok = false, ExitCode = 1, Error = "create failed" };
            return new ProcessResult { Ok = true, ExitCode = 0 };
        }
    }

    private static (int Code, string Out, string Err) CheckCli0210(CheckClients clients, params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CliApp.Run(args, so, se, CancellationToken.None, clients);
        return (code, so.ToString(), se.ToString());
    }

    private static CheckClients Clients0210(FakeOllama? o = null, IProcessRunner? p = null) => new()
    {
        Hub = new FakeHub(),
        Ollama = o ?? new FakeOllama { Version = new OllamaVersionResult { Ok = true, Version = "0.40.22" } },
        Process = p ?? new RecordingProcess0210(),
        OllamaModelsDir = Dir("full0210-ollama-empty"),
        NoLedger = true,
    };

    public static void Full0210_FullFlagParsingAndHelp()
    {
        var path = SaveTiny("full0210-parse");
        var proc = new RecordingProcess0210();
        var ollama = new FakeOllama { Version = new OllamaVersionResult { Ok = true, Version = "0.40.22" } };
        var (code, stdout, stderr) = CheckCli0210(Clients0210(ollama, proc), "check", path, "--full", "--json");
        True(code != 3, "--full accepted: " + stderr);
        using var doc = JsonDocument.Parse(stdout);
        True(proc.Calls.Any(c => c.Contains("create brainscan-tmp-", StringComparison.Ordinal)), "--full runs prompt/load tests through a temporary model: " + string.Join(" | ", proc.Calls));
        var (_, help, _) = Cli("check", "--help");
        True(help.Contains("--full", StringComparison.Ordinal) && help.Contains("--load-test and --prompt-tests together", StringComparison.Ordinal), "--full documented in check help: " + help);
    }

    public static void Full0210_PlainCheckStaysOfflineAndSpawnsNothing()
    {
        var path = SaveTiny("full0210-offline");
        var proc = new RecordingProcess0210();
        var ollama = new FakeOllama { Version = new OllamaVersionResult { Ok = true, Version = "0.40.22" } };
        var (_, stdout, _) = CheckCli0210(Clients0210(ollama, proc), "check", path, "--json");
        Eq(0, proc.Calls.Count(c => c.Contains("ollama", StringComparison.OrdinalIgnoreCase) || c.Contains("create ", StringComparison.Ordinal)), "plain check starts no ollama process: " + string.Join(" | ", proc.Calls));
        Eq(0, ollama.Sent.Count, "plain check sends no Ollama requests");
        True(!stdout.Contains("brainscan-tmp-", StringComparison.Ordinal), "no temporary model in plain check");
    }

    public static void Full0210_CheckFolderRunsEveryModel()
    {
        var dir = Dir("full0210-folder");
        Write("a.gguf", Tiny().Build(), dir);
        Write("b.gguf", Tiny().Build(), dir);
        File.WriteAllText(Path.Combine(dir, "notes.txt"), "not a model");
        var (code, stdout, stderr) = CheckCli0210(Clients0210(), "check", dir + Path.DirectorySeparatorChar + ".");
        True(code != 3, "folder accepted: " + stderr);
        Eq(2, stdout.Split("Brain Scan check:").Length - 1, "one report per model: " + stdout);
        var (jcode, json, _) = CheckCli0210(Clients0210(), "check", dir, "--json");
        using var doc = JsonDocument.Parse(json);
        Eq(JsonValueKind.Array, doc.RootElement.ValueKind, "folder JSON is an array");
        Eq(2, doc.RootElement.GetArrayLength(), "two models in JSON");
    }

    public static void Full0210_TempModelLifecycleCreateTestUnloadDelete()
    {
        var path = SaveTiny("full0210-temp");
        var proc = new RecordingProcess0210();
        var ollama = new FakeOllama { Version = new OllamaVersionResult { Ok = true, Version = "0.40.22" } };
        var o = Opt(ollama);
        o.Process = proc;
        o.OllamaModelsDir = Dir("full0210-ollama-empty");
        o.Online = true; o.LoadTest = true; o.PromptTests = "full";
        var report = RunCheck(path, o);
        var create = proc.Calls.FindIndex(c => c.Contains("create brainscan-tmp-", StringComparison.Ordinal));
        True(create >= 0, "temporary model created: " + string.Join(" | ", proc.Calls));
        var name = proc.Calls[create].Split(' ')[2];
        True(ollama.Sent.Any(r => r.Model == name), "prompt tests ran against the temporary model");
        True(ollama.Sent.Any(r => r.Model == name && r.KeepAliveZero), "temporary model unloaded with keep_alive 0");
        True(proc.Calls.Skip(create + 1).Any(c => c.Contains("rm " + name, StringComparison.Ordinal)), "temporary model removed: " + string.Join(" | ", proc.Calls));
        True(One(report, "backdoor").Status != CheckStatus.NotChecked || One(report, "quality").Status != CheckStatus.NotChecked, "prompt checks ran");

        // Failure during the prompt tests: still cleaned up.
        var proc2 = new RecordingProcess0210();
        var ollama2 = new FakeOllama { Version = new OllamaVersionResult { Ok = true, Version = "0.40.22" } };
        ollama2.OnGenerate = _ => throw new IOException("boom");
        var o2 = Opt(ollama2); o2.Process = proc2; o2.OllamaModelsDir = Dir("full0210-ollama-empty");
        o2.PromptTests = "full";
        try { RunCheck(path, o2); } catch (IOException) { }
        var c2 = proc2.Calls.FindIndex(c => c.Contains("create brainscan-tmp-", StringComparison.Ordinal));
        True(c2 >= 0 && proc2.Calls.Skip(c2 + 1).Any(c => c.Contains(" rm brainscan-tmp-", StringComparison.Ordinal)), "cleanup after failure: " + string.Join(" | ", proc2.Calls));

        // Cancellation: still cleaned up.
        var proc3 = new RecordingProcess0210();
        var ollama3 = new FakeOllama { Version = new OllamaVersionResult { Ok = true, Version = "0.40.22" } };
        using var cts = new CancellationTokenSource();
        ollama3.OnGenerate = _ => { cts.Cancel(); return new OllamaGenerateResult { Ok = true, Response = "ok", DoneReason = "stop" }; };
        var o3 = Opt(ollama3); o3.Process = proc3; o3.OllamaModelsDir = Dir("full0210-ollama-empty");
        o3.PromptTests = "full";
        try { ModelChecker.Run(path, o3, null, cts.Token); } catch (OperationCanceledException) { }
        var c3 = proc3.Calls.FindIndex(c => c.Contains("create brainscan-tmp-", StringComparison.Ordinal));
        True(c3 >= 0 && proc3.Calls.Skip(c3 + 1).Any(c => c.Contains(" rm brainscan-tmp-", StringComparison.Ordinal)), "cleanup after cancel: " + string.Join(" | ", proc3.Calls));
    }

    public static void Full0210_TempModelSkippedWhenAnotherModelLoaded()
    {
        var path = SaveTiny("full0210-busy");
        var proc = new RecordingProcess0210();
        var ollama = new FakeOllama { Version = new OllamaVersionResult { Ok = true, Version = "0.40.22" } };
        ollama.Running.Add("qwen3.5:9b");
        var o = Opt(ollama); o.Process = proc; o.OllamaModelsDir = Dir("full0210-ollama-empty");
        o.PromptTests = "full"; o.LoadTest = true;
        var report = RunCheck(path, o);
        Eq(0, proc.Calls.Count(c => c.Contains("create ", StringComparison.Ordinal)), "no temporary model while another model is loaded");
        Eq(0, ollama.Sent.Count, "no generate while another model is loaded");
        True(One(report, "backdoor").Details.Any(d => d.Contains("Another model is loaded", StringComparison.Ordinal)), "skip is noted: " + string.Join(" | ", One(report, "backdoor").Details));
    }

    public static void Full0210_ContextMenuUsesCheckFullPause()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var text = File.ReadAllText(Path.Combine(root, "installer", "install-context-menu.ps1"));
        var B = ((char)96).ToString() + '"';
        True(text.Contains("check " + B + "%1" + B + " --full --pause", StringComparison.Ordinal), ".gguf entry uses check --full --pause");
        True(text.Contains("check " + B + "%1\\." + B + " --full --pause", StringComparison.Ordinal), "folder entry uses check %1\\. --full --pause");
        True(text.Contains("check " + B + "%V\\." + B + " --full --pause", StringComparison.Ordinal), "background entry uses check %V\\. --full --pause");
        True(text.Contains("$env:SystemRoot", StringComparison.Ordinal) && text.Contains("System32\\conhost.exe", StringComparison.OrdinalIgnoreCase), "full conhost path kept");
    }
}
