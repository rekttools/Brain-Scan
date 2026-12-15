using System.Text.Json;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    private static readonly string HexA = new('a', 64), HexB = new('b', 64), HexC = new('c', 64), HexD = new('d', 64), HexT = new('e', 64), HexCfg = new('f', 64);

    /// <summary>A fake Ollama models folder: four model blobs, a few manifests, and one broken manifest.</summary>
    private static string MakeOllamaNamesFolder()
    {
        var root = Dir("ollama-" + Guid.NewGuid().ToString("N")[..8]);
        var blobs = Path.Combine(root, "blobs"); Directory.CreateDirectory(blobs);
        var gguf = Fixtures.Good().Build();
        foreach (var hex in new[] { HexA, HexB, HexC, HexD }) File.WriteAllBytes(Path.Combine(blobs, "sha256-" + hex), gguf);
        File.WriteAllText(Path.Combine(blobs, "sha256-" + HexT), "{{ .Prompt }}");
        string Layer(string type, string hex) => "{\"mediaType\":\"" + type + "\",\"digest\":\"sha256:" + hex + "\",\"size\":1}";
        void Manifest(string relative, params string[] layers)
        {
            var p = Path.Combine(new[] { root, "manifests" }.Concat(relative.Split('/')).ToArray());
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, "{\"schemaVersion\":2,\"config\":" + Layer("application/vnd.docker.container.image.v1+json", HexCfg) + ",\"layers\":[" + string.Join(",", layers) + "]}");
        }
        Manifest("registry.ollama.ai/library/qwen3.5/9b-q8_0", Layer(OllamaModels.ModelType, HexA), Layer(OllamaModels.ProjectorType, HexB), Layer(OllamaModels.TemplateType, HexT));
        Manifest("registry.ollama.ai/library/qwen3.5/latest", Layer(OllamaModels.ModelType, HexA));
        Manifest("hf.co/user/repo/Q4_K_M", Layer(OllamaModels.ModelType, HexC));
        Manifest("registry.ollama.ai/someone/custom/v1", Layer(OllamaModels.ModelType, HexC));
        var bad = Path.Combine(root, "manifests", "registry.ollama.ai", "library", "broken", "latest");
        Directory.CreateDirectory(Path.GetDirectoryName(bad)!); File.WriteAllText(bad, "this is not json");
        return root;
    }

    private static string NameBlob(string root, string hex) => Path.Combine(root, "blobs", "sha256-" + hex);

    public static void OllamaNames_ShortNameForDefaultRegistryAndFullPathOtherwise()
    {
        var root = MakeOllamaNamesFolder(); var idx = new OllamaNameIndex();
        Eq("qwen3.5:9b-q8_0", string.Join("|", idx.Lookup(NameBlob(root, HexB))!), "default registry, library");
        Eq("hf.co/user/repo:Q4_K_M|registry.ollama.ai/someone/custom:v1", string.Join("|", idx.Lookup(NameBlob(root, HexC))!), "full paths");
    }

    public static void OllamaNames_SharedBlobListsEveryTag()
    {
        var root = MakeOllamaNamesFolder(); var idx = new OllamaNameIndex();
        Eq("qwen3.5:9b-q8_0|qwen3.5:latest", string.Join("|", idx.Lookup(NameBlob(root, HexA))!), "two tags share one blob");
    }

    public static void OllamaNames_BlobInNoManifestAndNonBlobsAreTold()
    {
        var root = MakeOllamaNamesFolder(); var idx = new OllamaNameIndex();
        var orphan = idx.Lookup(NameBlob(root, HexD));
        True(orphan is not null && orphan.Count == 0, "orphan blob has no names");
        True(idx.Lookup(Path.Combine(root, "blobs", "model.gguf")) is null, "not a sha256 blob name");
        var elsewhere = Write("sha256-" + HexA, Fixtures.Good().Build(), Dir("not-a-blobs-folder"));
        True(idx.Lookup(elsewhere) is null, "blob name outside a blobs folder");
        Eq("sha256-dddddddddddd (not in any manifest)", OllamaNameIndex.ShortLabel(NameBlob(root, HexD), orphan), "short label");
    }

    public static void OllamaNames_SingleBlobShowsNamesEverywhere()
    {
        var root = MakeOllamaNamesFolder();
        var (code, o, e) = Cli(NameBlob(root, HexA));
        Eq(0, code, "exit");
        True(o.Contains("qwen3.5:9b-q8_0, qwen3.5:latest", StringComparison.Ordinal), "summary table: " + o);
        True(o.Contains("== qwen3.5:9b-q8_0, qwen3.5:latest (sha256-" + HexA + "): GOOD", StringComparison.Ordinal), "header: " + o);
        True(e.Contains("Scanning qwen3.5:9b-q8_0, qwen3.5:latest (sha256-" + HexA + ") (1/1)", StringComparison.Ordinal), "progress line: " + e);
        var (_, q, _) = Cli("-q", NameBlob(root, HexA));
        Eq("GOOD    qwen3.5:9b-q8_0, qwen3.5:latest (sha256-" + HexA + ")" + Environment.NewLine, q, "quiet line");
        var (_, orphan, _) = Cli(NameBlob(root, HexD));
        True(orphan.Contains(OllamaNameIndex.NotInManifest, StringComparison.Ordinal), "orphan: " + orphan);
    }

    public static void OllamaNames_FolderAndModelsRootWithRecursiveWork()
    {
        var root = MakeOllamaNamesFolder();
        foreach (var args in new[] { new[] { Path.Combine(root, "blobs") }, new[] { "-r", root } })
        {
            var (code, o, _) = Cli(args);
            Eq(0, code, "exit");
            True(o.Contains("hf.co/user/repo:Q4_K_M, registry.ollama.ai/someone/custom:v1", StringComparison.Ordinal), "full paths listed: " + o);
            True(o.Contains("== qwen3.5:9b-q8_0 (sha256-" + HexB + ")", StringComparison.Ordinal), "projector blob named: " + o);
            True(o.Contains("sha256-dddddddddddd (not in any manifest)", StringComparison.Ordinal), "orphan: " + o);
        }
        Eq(3, Cli(root).Code, "the models root without -r holds no model files itself");
    }

    public static void OllamaNames_JsonHasModelNamesArray()
    {
        var root = MakeOllamaNamesFolder();
        var (_, json, _) = Cli("--json", Path.Combine(root, "blobs"));
        using var doc = JsonDocument.Parse(json);
        var models = doc.RootElement.GetProperty("models").EnumerateArray().ToDictionary(m => m.GetProperty("name").GetString()!);
        string[] Names(string hex) => models["sha256-" + hex].GetProperty("model_names").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Eq("qwen3.5:9b-q8_0|qwen3.5:latest", string.Join("|", Names(HexA)), "shared blob");
        Eq(0, Names(HexD).Length, "orphan has an empty array");
        True(models["sha256-" + HexD].GetProperty("in_ollama_manifest").GetBoolean() == false, "orphan flagged");
        True(models["sha256-" + HexA].GetProperty("in_ollama_manifest").GetBoolean(), "named flagged");
        var plain = Write("plain-model.gguf", Fixtures.Good().Build(), Dir("ollama-plain"));
        var (_, pj, _) = Cli("--json", plain);
        using var pd = JsonDocument.Parse(pj);
        var pm = pd.RootElement.GetProperty("models")[0];
        Eq(0, pm.GetProperty("model_names").GetArrayLength(), "normal file has an empty array");
        True(!pm.TryGetProperty("in_ollama_manifest", out _), "normal file has no ollama flag");
    }

    public static void OllamaNames_ReportsCarryNamesAndNothingIsWrittenInTheOllamaFolder()
    {
        var root = MakeOllamaNamesFolder();
        string Snapshot() => string.Join(";", Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal)
            .Select(p => p + "|" + (File.Exists(p) ? new FileInfo(p).Length + "|" + File.GetLastWriteTimeUtc(p).Ticks : "dir")));
        var before = Snapshot();
        var outDir = Dir("ollama-reports");
        var md = Path.Combine(outDir, "r-" + Guid.NewGuid().ToString("N")[..6] + ".md");
        var js = Path.Combine(outDir, "r-" + Guid.NewGuid().ToString("N")[..6] + ".json");
        Cli("--report", md, NameBlob(root, HexA));
        Cli("--report", js, NameBlob(root, HexA));
        True(File.ReadAllText(md).Contains("qwen3.5:9b-q8_0, qwen3.5:latest", StringComparison.Ordinal), "markdown report names");
        True(File.ReadAllText(js).Contains("\"model_names\"", StringComparison.Ordinal), "json report names");
        Eq(before, Snapshot(), "Ollama folder untouched");
        var (code, _, err) = Cli("--report", Path.Combine(root, "blobs", "x.md"), NameBlob(root, HexA));
        Eq(3, code, "report into the blobs folder is refused"); True(err.Contains("refusing", StringComparison.Ordinal), err);
    }
}
