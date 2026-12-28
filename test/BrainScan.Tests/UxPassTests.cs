using System.Text.Json;
using BrainScan.Cli;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    public static void Ux_DoubleClickQuickstartHelper()
    {
        True(CliUx.ShouldShowDoubleClickQuickstart(0, true, 1, false, false, false), "double-click");
        True(!CliUx.ShouldShowDoubleClickQuickstart(0, true, 2, false, false, false), "count 2");
        True(!CliUx.ShouldShowDoubleClickQuickstart(0, true, 0, false, false, false), "failed count");
        True(!CliUx.ShouldShowDoubleClickQuickstart(0, true, 3, false, false, false), "count 3");
        True(!CliUx.ShouldShowDoubleClickQuickstart(0, true, 1, true, false, false), "stdin redirected");
        True(!CliUx.ShouldShowDoubleClickQuickstart(0, true, 1, false, true, false), "stdout redirected");
        True(!CliUx.ShouldShowDoubleClickQuickstart(0, true, 1, false, false, true), "stderr redirected");
        True(!CliUx.ShouldShowDoubleClickQuickstart(0, false, 1, false, false, false), "non-Windows");
        True(!CliUx.ShouldShowDoubleClickQuickstart(1, true, 1, false, false, false), "args present");
        True(!CliUx.ShouldShowDoubleClickQuickstart(2, true, 1, false, false, false), "two args");
        Eq("Press any key to close...", CliUx.PressAnyKeyToClose, "key prompt");
        True(CliUx.DoubleClickQuickstart.Contains(@"brainscan C:\Models\Qwen3-8B-Q4_K_M.gguf", StringComparison.Ordinal), "windows example");
        True(CliUx.DoubleClickQuickstart.Contains(@"brainscan C:\Models", StringComparison.Ordinal), "folder example");
        True(CliUx.DoubleClickQuickstart.Contains("brainscan check --ollama qwen3.5:2b-q8_0", StringComparison.Ordinal), "ollama example");
    }

    public static void Ux_NoArgsKeepsTheOldError()
    {
        var (code, stdout, err) = Cli();
        Eq(3, code, err);
        True(err.Contains("error: give a GGUF file or a folder to scan.", StringComparison.Ordinal), err);
        True(err.Contains("Run 'brainscan --help' for usage.", StringComparison.Ordinal), err);
        True(!stdout.Contains("Press any key", StringComparison.Ordinal) && !err.Contains("Press any key", StringComparison.Ordinal), stdout + err);
        True(!stdout.Contains("Copy one of these", StringComparison.Ordinal), "CliApp.Run does not block on a key");
    }

    public static void Ux_MistakenVerb()
    {
        foreach (var verb in new[] { "scan", "verify", "test", "inspect", "analyze", "analyse", "audit", "run", "check-model" })
            True(CliUx.IsMistakenVerb(verb) && CliUx.IsMistakenVerb(verb.ToUpperInvariant()), verb);
        True(!CliUx.IsMistakenVerb("check"), "check is a real command");
        True(!CliUx.IsMistakenVerb("help"), "help is a real command");
        True(!CliUx.IsMistakenVerb("model.gguf"), "a file name is not a verb");
        var scan = CliUx.MistakenVerbError("scan");
        True(scan.Contains("error: 'scan' is not a command. To scan a file or folder: brainscan <file-or-folder>", StringComparison.Ordinal), scan);
        True(scan.Contains("To run the full model check: brainscan check <file.gguf>   or   brainscan check --ollama <model>", StringComparison.Ordinal), scan);

        foreach (var verb in new[] { "scan", "analyse", "check-model", "SCAN" })
        {
            if (CliUx.PathExists(verb)) continue;
            var (code, _, err) = Cli(verb, "foo.gguf");
            Eq(3, code, verb + " " + err);
            True(err.Contains("'" + verb + "' is not a command.", StringComparison.Ordinal), err);
            True(err.Contains("brainscan check <file.gguf>   or   brainscan check --ollama <model>", StringComparison.Ordinal), err);
            True(!err.Contains("Not found:", StringComparison.Ordinal), err);
        }

        var folder = Dir("ux-real-folder");
        True(CliUx.ScanPositionalProblem(new[] { folder }) is null, "an existing folder is not a usage hint");
    }

    public static void Ux_OllamaModelNameInsteadOfNotFound()
    {
        True(CliUx.LooksLikeOllamaModelName("qwen3.5:2b"), "short tag");
        True(CliUx.LooksLikeOllamaModelName("qwen3.5:2b-q8_0"), "quant tag");
        True(CliUx.LooksLikeOllamaModelName("hf.co/Qwen/Qwen3-GGUF:Q8_0"), "hf.co name");
        True(!CliUx.LooksLikeOllamaModelName("missing-ordinary-brainscan-file.gguf"), "ordinary file");
        True(!CliUx.LooksLikeOllamaModelName(@"C:\Models\Qwen3-8B-Q4_K_M.gguf"), "drive backslash");
        True(!CliUx.LooksLikeOllamaModelName("D:/Models/Qwen3-8B-Q4_K_M.gguf"), "drive slash");
        True(CliUx.IsWindowsDrivePath(@"C:\Models\file.gguf") && CliUx.IsWindowsDrivePath("D:/Models/file.gguf"), "drive paths");

        var (code, _, err) = Cli("qwen3.5:2b-q8_0");
        Eq(3, code, err);
        True(err.Contains("error: 'qwen3.5:2b-q8_0' looks like an Ollama model name, not a file. Add --ollama:", StringComparison.Ordinal), err);
        True(err.Contains("  brainscan check --ollama qwen3.5:2b-q8_0", StringComparison.Ordinal), err);
        True(!err.Contains("Not found:", StringComparison.Ordinal), err);

        var (checkCode, _, checkErr) = Cli("check", "qwen3.5:2b");
        Eq(3, checkCode, checkErr);
        True(checkErr.Contains("error: 'qwen3.5:2b' looks like an Ollama model name, not a file. Add --ollama:", StringComparison.Ordinal), checkErr);
        True(checkErr.Contains("  brainscan check --ollama qwen3.5:2b", StringComparison.Ordinal), checkErr);
    }

    public static void Ux_DrivePathAndOrdinaryMissingStayNotFound()
    {
        foreach (var path in new[] { @"C:\no-such-brainscan-ux\missing.gguf", "D:/no-such-brainscan-ux/missing.gguf" })
        {
            var (code, _, err) = Cli(path);
            Eq(3, code, path + " " + err);
            True(err.Contains("Not found:", StringComparison.Ordinal) && err.Contains(path, StringComparison.Ordinal), err);
            True(!err.Contains("looks like an Ollama model name", StringComparison.Ordinal), err);
            True(!err.Contains("is not a command", StringComparison.Ordinal), err);
        }

        var (plain, _, plainErr) = Cli("missing-ordinary-brainscan-file.gguf");
        Eq(3, plain, plainErr);
        True(plainErr.Contains("Not found: missing-ordinary-brainscan-file.gguf", StringComparison.Ordinal), plainErr);
        True(!plainErr.Contains("looks like an Ollama model name", StringComparison.Ordinal), plainErr);
        True(!plainErr.Contains("is not a command", StringComparison.Ordinal), plainErr);
    }

    public static void Ux_OllamaSuggestionsFromModelsFolder()
    {
        var root = Dir("ux-ollama-suggest");
        void Manifest(string model, string tag)
        {
            var path = Path.Combine(root, "manifests", "registry.ollama.ai", "library", model, tag);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{\"layers\":[]}");
        }
        Manifest("qwen3.5", "4b");
        Manifest("qwen3.5", "2b-q8_0");
        Manifest("qwen35", "2b");
        Manifest("llama3", "8b");
        for (int i = 0; i < 6; i++) Manifest("qwen3.5", "extra" + i);

        True(OllamaNameIndex.TryListModelNames(root, out var listed), "listed");
        True(listed.Contains("qwen3.5:2b-q8_0") && listed.Contains("llama3:8b"), string.Join(", ", listed));
        var suggested = OllamaNameIndex.SuggestModelNames("qwen3.5:99b", listed);
        Eq(5, suggested.Count, "capped at 5: " + string.Join(", ", suggested));
        Eq("qwen3.5:2b-q8_0", suggested[0], string.Join(", ", suggested));
        True(suggested.All(s => s.StartsWith("qwen3.5:", StringComparison.Ordinal)), "same base fills the list before other names: " + string.Join(", ", suggested));
        True(!suggested.Contains("llama3:8b"), "unrelated name is left out");

        var close = OllamaNameIndex.SuggestModelNames("qwen35:9b", new[] { "llama3:8b", "qwen3.5:2b" });
        Eq("qwen3.5:2b", string.Join(",", close), "close spelling");

        var opt = new CheckOptions { OllamaName = "qwen3.5:99b", OllamaModelsDir = root, NoLedger = true };
        try { OllamaModels.Resolve(opt); throw new Exception("should be missing"); }
        catch (FileNotFoundException ex)
        {
            True(ex.Message.StartsWith("Ollama model 'qwen3.5:99b' was not found. Searched: ", StringComparison.Ordinal), ex.Message);
            True(ex.Message.Contains(root, StringComparison.Ordinal), ex.Message);
            True(ex.Message.Contains("Closest installed models:", StringComparison.Ordinal), ex.Message);
            int first = ex.Message.IndexOf("qwen3.5:2b-q8_0", StringComparison.Ordinal);
            True(first >= 0, ex.Message);
            True(!ex.Message.Contains("llama3:8b", StringComparison.Ordinal), ex.Message);
            True(!ex.Message.Contains("Run 'ollama list'", StringComparison.Ordinal), ex.Message);
        }

        var none = new CheckOptions { OllamaName = "nonexistent-model:99b", OllamaModelsDir = root, NoLedger = true };
        try { OllamaModels.Resolve(none); throw new Exception("should be missing"); }
        catch (FileNotFoundException ex)
        {
            True(ex.Message.Contains("Ollama model 'nonexistent-model:99b' was not found. Searched:", StringComparison.Ordinal), ex.Message);
            True(ex.Message.Contains("Run 'ollama list' to see installed models.", StringComparison.Ordinal), ex.Message);
            True(!ex.Message.Contains("Closest installed", StringComparison.Ordinal), ex.Message);
        }

        var empty = Dir("ux-ollama-empty");
        True(OllamaNameIndex.TryListModelNames(empty, out var emptyNames), "empty root is readable");
        Eq(0, emptyNames.Count, "no manifests");
        var emptyMsg = OllamaModels.NotFoundMessage("nonexistent-model:99b", new[] { empty });
        True(emptyMsg.Contains("was not found. Searched:", StringComparison.Ordinal), emptyMsg);
        True(emptyMsg.Contains("Run 'ollama list' to see installed models.", StringComparison.Ordinal), emptyMsg);

        var fileRoot = Path.Combine(empty, "not-a-folder.txt");
        File.WriteAllText(fileRoot, "x");
        True(!OllamaNameIndex.TryListModelNames(fileRoot, out _), "a file cannot be read as a models folder");
        True(!OllamaNameIndex.TryListModelNames("   ", out _), "a blank path cannot be read");
        var unreadable = OllamaModels.NotFoundMessage("nonexistent-model:99b", new[] { fileRoot });
        True(unreadable.Contains("was not found. Searched:", StringComparison.Ordinal), unreadable);
        True(unreadable.Contains("Run 'ollama list' to see installed models.", StringComparison.Ordinal), unreadable);
    }

    public static void Ux_HelpExamplesAndCheckHelp()
    {
        var (code, stdout, err) = Cli("--help");
        Eq(0, code, err);
        True(stdout.EndsWith("\n", StringComparison.Ordinal), "help newline");
        int examples = stdout.IndexOf("Examples:", StringComparison.Ordinal);
        int scan = stdout.IndexOf("\nScan:", StringComparison.Ordinal);
        True(examples >= 0 && scan > examples, "examples before the flag wall");
        True(stdout.Contains(@"C:\Models\Qwen3-8B-Q4_K_M.gguf", StringComparison.Ordinal), stdout);
        True(stdout.Contains("brainscan check --ollama qwen3.5:2b-q8_0", StringComparison.Ordinal), stdout);
        True(stdout.Contains("reads and checks every byte of the file to verify integrity", StringComparison.Ordinal), stdout);
        True(stdout.Contains("goes online to check sources, loads the model, and runs the prompt tests", StringComparison.Ordinal), stdout);
        True(stdout.Contains("up to date.", StringComparison.Ordinal), stdout);
        True(stdout.Contains("--pause", StringComparison.Ordinal) && stdout.Contains("--warn-ratio", StringComparison.Ordinal), "main help keeps the scan flags");

        var (c1, h1, e1) = Cli("check", "--help");
        var (c2, h2, e2) = Cli("check", "-h");
        var (c3, h3, e3) = Cli("help", "check");
        var (c4, h4, e4) = Cli("HELP", "CHECK");
        Eq(0, c1, e1);
        Eq(0, c2, e2);
        Eq(0, c3, e3);
        Eq(0, c4, e4);
        foreach (var h in new[] { h1, h2, h3, h4 })
        {
            True(h.EndsWith("\n", StringComparison.Ordinal), "check help newline");
            True(h.Contains("What check does:", StringComparison.Ordinal), h);
            True(h.Contains("brainscan check <file.gguf>", StringComparison.Ordinal), h);
            True(h.Contains("brainscan check --ollama NAME[:TAG]", StringComparison.Ordinal), h);
            True(h.Contains("brainscan check --ollama qwen3.5:2b-q8_0", StringComparison.Ordinal), h);
            True(h.Contains("--ollama", StringComparison.Ordinal) && h.Contains("--prompt-tests", StringComparison.Ordinal), h);
            True(h.Contains("--full", StringComparison.Ordinal) && h.Contains("--load-test and --prompt-tests together", StringComparison.Ordinal), h);
            True(h.Contains("goes online to check sources, loads the model, and runs the prompt tests", StringComparison.OrdinalIgnoreCase), h);
            True(h.Contains("Full model check", StringComparison.Ordinal), h);
            True(h.Contains("can't run code on its own", StringComparison.Ordinal), h);
            True(!h.Contains("--warn-ratio", StringComparison.Ordinal), "no scan flag wall");
            True(!h.Contains("--manifest", StringComparison.Ordinal), "no integrity flag wall");
            True(!h.Contains("--compare", StringComparison.Ordinal), "no compare flag");
            True(!h.Contains("--recursive", StringComparison.Ordinal), "no recursive flag");
        }
        Eq(h1, h2, "check -h matches check --help");
        Eq(h1, h3, "help check matches check --help");
        Eq(h1, h4, "HELP CHECK matches check --help");

        var (alone, aloneOut, aloneErr) = Cli("help");
        Eq(0, alone, aloneErr);
        True(aloneOut.Contains("Examples:", StringComparison.Ordinal) && aloneOut.Contains("\nScan:", StringComparison.Ordinal), "help alone is the main help");

        var (bad, _, badErr) = Cli("help", "scan");
        Eq(3, bad, badErr);
        True(badErr.Contains("is not a help topic", StringComparison.Ordinal), badErr);
    }

    public static void Ux_NotCheckedReadsAsOptional()
    {
        var path = SaveTiny("ux-not-checked");
        var (code, stdout, stderr) = CheckCli(null, null, "check", path, "--no-ledger");
        Eq(0, code, stdout + stderr);
        True(stdout.Contains("Overall: GOOD", StringComparison.Ordinal), stdout);
        Eq(2, CountOf(stdout, "Optional, not requested. Add --prompt-tests to run."), stdout);
        int hidden = stdout.IndexOf("Hidden behavior", StringComparison.Ordinal);
        True(hidden >= 0, stdout);
        var window = stdout.Substring(hidden, Math.Min(100, stdout.Length - hidden));
        True(window.Contains("Optional, not requested. Add --prompt-tests to run.", StringComparison.Ordinal), window);
        True(stdout.Contains("[NOT CHECKED]", StringComparison.Ordinal), stdout);
        True(stdout.Contains("Change history was not recorded (--no-ledger). Not a failure.", StringComparison.Ordinal), stdout);
        True(stdout.Contains("No image add-on found; that's normal for text-only models. Not a failure.", StringComparison.Ordinal), stdout);

        var report = RunCheck(path, Opt());
        Eq(CheckStatus.Good, report.Overall, "overall ignores not checked");
        Eq(0, CheckReportWriter.ExitCode(report), "exit code ignores not checked");
        var source = One(report, "source");
        Eq(CheckStatus.NotChecked, source.Status, source.Reason);
        True(source.Reason.Contains("--no-ledger", StringComparison.Ordinal), source.Reason);
        True(!source.Reason.Contains("Optional, not requested", StringComparison.Ordinal), "a --no-ledger line is not an optional request");
        True(source.Details.Any(d => d.Contains("Couldn't check offline", StringComparison.Ordinal)), string.Join(" | ", source.Details));
        var addon = One(report, "addon");
        Eq(CheckStatus.NotChecked, addon.Status, addon.Reason);
        True(addon.Reason.Contains("no image add-on", StringComparison.OrdinalIgnoreCase), addon.Reason);
        True(!addon.Reason.Contains("Optional, not requested", StringComparison.Ordinal), addon.Reason);

        var (jsonCode, json, jsonErr) = CheckCli(null, null, "check", path, "--json", "--no-ledger");
        Eq(0, jsonCode, jsonErr);
        using var doc = JsonDocument.Parse(json);
        Eq("GOOD", doc.RootElement.GetProperty("overall").GetString(), "json overall");
        Eq(9, doc.RootElement.GetProperty("checks").GetArrayLength(), "nine checks");
        foreach (var check in doc.RootElement.GetProperty("checks").EnumerateArray())
        {
            var status = check.GetProperty("status").GetString();
            True(status is "GOOD" or "WARNING" or "BAD" or "NOT_CHECKED", status ?? "null");
            True(check.TryGetProperty("number", out _), "number");
            True(check.TryGetProperty("id", out _), "id");
            True(check.TryGetProperty("title", out _), "title");
            True(check.TryGetProperty("reason", out _), "reason");
            True(check.TryGetProperty("what_to_do", out _), "what_to_do");
            True(check.TryGetProperty("details", out _), "details");
            True(check.TryGetProperty("data", out _), "data");
        }
        True(json.Contains("\"status\": \"NOT_CHECKED\"", StringComparison.Ordinal), json);
        True(!json.Contains("[NOT CHECKED]", StringComparison.Ordinal), "json keeps the status token");
    }
}
