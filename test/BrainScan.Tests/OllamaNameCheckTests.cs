using System.Security.Cryptography;
using System.Text.Json;
using BrainScan.Cli;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    /// <summary>A fake Ollama folder with one real-hash model blob used by two tags (tiny:latest and tiny:q8).</summary>
    private static (string Root, string Blob, string Hex) MakeCheckOllama()
    {
        var root = Dir("ollama-chk-" + Guid.NewGuid().ToString("N")[..8]);
        var blobs = Path.Combine(root, "blobs"); Directory.CreateDirectory(blobs);
        var bytes = Fixtures.Good().Build();
        var hex = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var blob = Path.Combine(blobs, "sha256-" + hex);
        File.WriteAllBytes(blob, bytes);
        var layer = "{\"mediaType\":\"" + OllamaModels.ModelType + "\",\"digest\":\"sha256:" + hex + "\",\"size\":1}";
        foreach (var tag in new[] { "latest", "q8" })
        {
            var p = Path.Combine(root, "manifests", "registry.ollama.ai", "library", "tiny", tag);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, "{\"schemaVersion\":2,\"layers\":[" + layer + "]}");
        }
        return (root, blob, hex);
    }

    private static CheckOptions OllamaOpt(string root)
    {
        var o = Opt(); o.OllamaModelsDir = root; return o;
    }

    public static void OllamaNamesCheck_HeaderAndJsonAndReportsShowNames()
    {
        var (root, blob, hex) = MakeCheckOllama();
        var report = RunCheck(blob, OllamaOpt(root));
        var want = "tiny:latest, tiny:q8 (sha256-" + hex + ")";
        True(CheckReportWriter.Text(report, false, false).Contains("Brain Scan check: " + want, StringComparison.Ordinal), "text header");
        True(CheckReportWriter.Markdown(report, "t").Contains("Model: " + want, StringComparison.Ordinal), "markdown header");
        using var doc = JsonDocument.Parse(CheckReportWriter.Json(report, "t"));
        Eq("sha256-" + hex, doc.RootElement.GetProperty("name").GetString(), "json name stays the file name");
        Eq("tiny:latest|tiny:q8", string.Join("|", doc.RootElement.GetProperty("model_names").EnumerateArray().Select(x => x.GetString())), "json model_names");
        True(doc.RootElement.GetProperty("in_ollama_manifest").GetBoolean(), "json flag");
        var plain = Write("plain-check.gguf", Fixtures.Good().Build(), Dir("ollama-chk-plain"));
        using var pd = JsonDocument.Parse(CheckReportWriter.Json(RunCheck(plain, Opt()), "t"));
        Eq(0, pd.RootElement.GetProperty("model_names").GetArrayLength(), "normal file: empty array");
        True(!pd.RootElement.TryGetProperty("in_ollama_manifest", out _), "normal file: no flag");
    }

    public static void OllamaNamesCheck_OllamaNameAndBlobPathGiveTheSameHeader()
    {
        var (root, blob, hex) = MakeCheckOllama();
        var byBlob = RunCheck(blob, OllamaOpt(root));
        var o = OllamaOpt(root); o.OllamaName = "tiny:q8";
        var byName = RunCheck("", o);
        Eq(CheckReportWriter.Text(byBlob, false, false).Split('\n')[0], CheckReportWriter.Text(byName, false, false).Split('\n')[0], "same header");
        Eq("tiny:latest|tiny:q8", string.Join("|", byName.Health.ModelNames), "names");
        // And through the command line.
        var clients = new CheckClients { Hub = new FakeHub(), Ollama = new FakeOllama(), Process = new FakeProcess(), OllamaModelsDir = root, NoLedger = true };
        var so = new StringWriter(); var se = new StringWriter();
        CliApp.Run(new[] { "check", "--ollama", "tiny:latest" }, so, se, CancellationToken.None, clients);
        True(so.ToString().StartsWith("Brain Scan check: tiny:latest, tiny:q8 (sha256-" + hex + ")", StringComparison.Ordinal), so.ToString());
    }

    public static void OllamaNamesCheck_SectionsAndLedgerNameTheModel()
    {
        var (root, blob, hex) = MakeCheckOllama();
        var ledger = Path.Combine(Dir("ollama-chk-ledger"), "ledger-" + Guid.NewGuid().ToString("N")[..6] + ".json");
        var o = OllamaOpt(root); o.NoLedger = false; o.LedgerPath = ledger;
        var report = RunCheck(blob, o);
        var source = One(report, "source");
        True(source.Details.Any(d => d.StartsWith("tiny:latest, tiny:q8 (sha256-" + hex + ") SHA-256 ", StringComparison.Ordinal)), "ledger detail line: " + string.Join(" | ", source.Details));
        True(File.ReadAllText(ledger).Contains("\"model_names\"", StringComparison.Ordinal), "ledger file keeps the names");
        var second = One(RunCheck(blob, o), "source");
        True(File.ReadAllText(ledger).Contains("tiny:q8", StringComparison.Ordinal), "ledger names kept on the second run");
        // The add-on section names a projector blob by its model.
        var projector = Fixtures.Good().Build();
        var phex = Convert.ToHexString(SHA256.HashData(projector)).ToLowerInvariant();
        var pblob = Path.Combine(root, "blobs", "sha256-" + phex); File.WriteAllBytes(pblob, projector);
        var pm = Path.Combine(root, "manifests", "registry.ollama.ai", "library", "tinyvision", "latest");
        Directory.CreateDirectory(Path.GetDirectoryName(pm)!);
        File.WriteAllText(pm, "{\"layers\":[{\"mediaType\":\"" + OllamaModels.ProjectorType + "\",\"digest\":\"sha256:" + phex + "\"}]}");
        var o2 = OllamaOpt(root); o2.MmprojPath = pblob;
        var addon = One(RunCheck(blob, o2), "addon");
        True(addon.Details.Any(d => d.Contains("tinyvision:latest (sha256-" + phex + ")", StringComparison.Ordinal)), "add-on detail: " + string.Join(" | ", addon.Details));
    }

    public static void OllamaNamesCheck_ErrorsNameTheModel()
    {
        var (root, _, _) = MakeCheckOllama();
        var gone = new string('9', 64);
        var m = Path.Combine(root, "manifests", "registry.ollama.ai", "library", "ghost", "latest");
        Directory.CreateDirectory(Path.GetDirectoryName(m)!);
        File.WriteAllText(m, "{\"layers\":[{\"mediaType\":\"" + OllamaModels.ModelType + "\",\"digest\":\"sha256:" + gone + "\"}]}");
        var ex = Throws<FileNotFoundException>(() => RunCheck(Path.Combine(root, "blobs", "sha256-" + gone), OllamaOpt(root)));
        True(ex.Message.Contains("ghost:latest (sha256-" + gone + ")", StringComparison.Ordinal), ex.Message);
        var o = OllamaOpt(root); o.OllamaName = "ghost:latest";
        var ex2 = Throws<FileNotFoundException>(() => RunCheck("", o));
        True(ex2.Message.Contains("ghost:latest", StringComparison.Ordinal) && ex2.Message.Contains("sha256-" + gone, StringComparison.Ordinal), ex2.Message);
    }

    public static void OllamaNamesSweep_EveryOtherCommandNamesTheModel()
    {
        var root = MakeOllamaNamesFolder();
        var blob = NameBlob(root, HexA);
        var want = "qwen3.5:9b-q8_0, qwen3.5:latest (sha256-" + HexA + ")";
        // --sha256 and --expect-sha256 findings
        var (_, o1, _) = Cli("--sha256", blob);
        True(o1.Contains("[BAD ] " + want + ": SHA-256 does not match", StringComparison.Ordinal), "--sha256 finding: " + o1);
        True(o1.Contains("sha256 " + want + ": ", StringComparison.Ordinal), "hash line: " + o1);
        var (_, o2, _) = Cli("--expect-sha256", new string('0', 64), blob);
        True(o2.Contains("[BAD ] " + want + ": SHA-256 does not match", StringComparison.Ordinal), "--expect-sha256: " + o2);
        // --compare names the reference
        var (_, _, e3) = Cli("--compare", NameBlob(root, HexB), blob);
        True(e3.Contains("Scanning reference qwen3.5:9b-q8_0 (sha256-" + HexB + ")", StringComparison.Ordinal), "--compare: " + e3);
        // --manifest then --verify
        var mf = Path.Combine(Dir("ollama-manifests-out"), "m-" + Guid.NewGuid().ToString("N")[..6] + ".json");
        var (_, _, e4) = Cli("--manifest", mf, blob);
        True(e4.Contains("Manifest saved: " + mf + " (for " + want + ")", StringComparison.Ordinal), "--manifest message: " + e4);
        using (var md = JsonDocument.Parse(File.ReadAllText(mf)))
            Eq("qwen3.5:9b-q8_0|qwen3.5:latest", string.Join("|", md.RootElement.GetProperty("model_names").EnumerateArray().Select(x => x.GetString())), "manifest model_names");
        var (c5, o5, _) = Cli("--verify", mf, blob);
        Eq(0, c5, "verify ok"); True(o5.Contains("== " + want + ": GOOD", StringComparison.Ordinal), "--verify header: " + o5);
        // a blob that is not a GGUF file: the finding names the model
        var (_, o6, _) = Cli(NameBlob(root, HexT));
        True(o6.Contains("qwen3.5:9b-q8_0 (sha256-" + HexT + ")", StringComparison.Ordinal), "not-a-gguf blob: " + o6);
        // missing blob that a manifest lists
        var (c7, _, e7) = Cli(NameBlob(root, HexCfg));
        Eq(3, c7, "missing blob exit"); True(e7.Contains("Not found:", StringComparison.Ordinal) && e7.Contains("qwen3.5:9b-q8_0", StringComparison.Ordinal), "not found names the model: " + e7);
        // refusing to overwrite a model file
        var (c8, _, e8) = Cli("--report", blob, blob);
        Eq(3, c8, "refused"); True(e8.Contains("refusing to write over a model file", StringComparison.Ordinal) && e8.Contains(want, StringComparison.Ordinal), e8);
        // plain files keep their plain names
        var plain = Write("plain-sweep.gguf", Fixtures.Good().Build(), Dir("ollama-sweep-plain"));
        var (_, o9, e9) = Cli("--sha256", plain);
        True(o9.Contains("== plain-sweep.gguf: GOOD", StringComparison.Ordinal) && e9.Contains("Scanning plain-sweep.gguf (1/1)", StringComparison.Ordinal), "plain file output unchanged: " + o9 + e9);
    }

    private static TEx Throws<TEx>(Action a) where TEx : Exception
    {
        try { a(); }
        catch (TEx ex) { return ex; }
        throw new Exception("expected " + typeof(TEx).Name);
    }
}
