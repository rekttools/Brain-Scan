using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    private static byte[] ManifestHardeningNan(float mark)
    {
        var writer = new GgufWriter();
        writer.Str("general.architecture", "llama").Str("general.name", "damaged").U32("general.file_type", 0);
        writer.Add("blk.0.ffn.weight", GgmlTypes.F32, new ulong[] { 4 }, GgufWriter.F32(new[] { 1f, float.NaN, mark, 1f }));
        return writer.Build();
    }

    public static void ManifestHardening_UnknownLayersAreNotSilent()
    {
        var root = Dir("mh-layers-" + Guid.NewGuid().ToString("N"));
        var good = Tiny().Build();
        var nanA = ManifestHardeningNan(2f);
        var nanB = ManifestHardeningNan(3f);
        var goodHex = V2Blob(root, good);
        var nanHexA = V2Blob(root, nanA);
        var nanHexB = V2Blob(root, nanB);
        var textHex = V2Blob(root, Encoding.UTF8.GetBytes("not-a-gguf"));
        var json = "{\"layers\":[" +
            V2Layer(goodHex) + "," +
            "{\"digest\":\"sha256:" + nanHexA + "\",\"from\":\"bad-nan-f32-00002-of-00002.gguf\"}," +
            "{\"mediaType\":\"application/vnd.ollama.image.draft\",\"digest\":\"sha256:" + nanHexB + "\"}," +
            "{\"mediaType\":\"application/vnd.example.unknown\",\"digest\":\"sha256:" + textHex + "\"}," +
            "\"not-a-layer\",7]}";
        V2Manifest(root, Path.Combine("manifests-v2", "ollama.com", "library", "layers", "latest"), json);

        var report = RunCheck("", V2Opt(root, "layers"));
        Eq(CheckStatus.Bad, report.Overall, "overall " + report.Overall + " " + string.Join(" | ", report.Health.Findings.Select(f => f.Code + ":" + f.Message)));
        Has(report.Health, "nan-inf", Severity.Bad);
        long expect = good.LongLength + nanA.LongLength + nanB.LongLength;
        Eq(expect, report.Health.BytesHashed, "hashed");
        Eq(expect, report.Health.TotalBytes, "total");
        Eq(3, report.Health.Files.Count, "scanned files");
        True(report.Health.ModelLayersAreMainOnly(goodHex), "main part order");

        var summary = report.Health.Findings.First(f => f.Code == "split-summary").Message;
        True(summary.Contains(nanHexA, StringComparison.OrdinalIgnoreCase), summary);
        True(summary.Contains(nanHexB, StringComparison.OrdinalIgnoreCase), summary);
        True(summary.Contains("not scanned", StringComparison.Ordinal), summary);
        True(summary.Contains("layer 2", StringComparison.OrdinalIgnoreCase), summary);
        True(summary.Contains("layer 3", StringComparison.OrdinalIgnoreCase), summary);
        var text = CheckReportWriter.Text(report, details: false, showTemplate: false);
        var markdown = CheckReportWriter.Markdown(report, "test");
        var jsonOut = CheckReportWriter.Json(report, "test");
        True(text.Contains("not scanned", StringComparison.Ordinal), text);
        True(text.Contains(expect.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), text);
        True(markdown.Contains("not scanned", StringComparison.Ordinal), markdown);
        True(markdown.Contains(expect.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), markdown);
        using var doc = JsonDocument.Parse(jsonOut);
        var coverage = doc.RootElement.GetProperty("health").GetProperty("coverage");
        Eq(expect, coverage.GetProperty("bytes_hashed").GetInt64(), "json hashed");
        Eq(expect, coverage.GetProperty("bytes_total").GetInt64(), "json total");
        Eq(3, coverage.GetProperty("files").GetInt32(), "json files");
        Eq(3, coverage.GetProperty("parts").GetInt32(), "json parts");
        var covered = coverage.GetProperty("summary").GetString() ?? "";
        True(covered.Contains("not scanned", StringComparison.Ordinal), covered);
        True(covered.Contains(nanHexA, StringComparison.OrdinalIgnoreCase), covered);
        True(report.Health.Findings.Any(f => f.Code == "ollama-layer" && f.Severity == Severity.Warning && f.Message.Contains("Layer 4", StringComparison.Ordinal) && f.Message.Contains(textHex, StringComparison.OrdinalIgnoreCase)), "unknown text layer");
        True(report.Health.Findings.Any(f => f.Code == "ollama-layer" && f.Message.Contains("Layer 5", StringComparison.Ordinal) && f.Message.Contains("not a layer object", StringComparison.Ordinal)), "string layer");
        True(report.Health.Findings.Any(f => f.Code == "ollama-layer" && f.Message.Contains("Layer 6", StringComparison.Ordinal) && f.Message.Contains("no digest", StringComparison.Ordinal)), "number layer");

        var promptRoot = Dir("mh-prompt-" + Guid.NewGuid().ToString("N"));
        var weights = V2Blob(promptRoot, good);
        var prompt = V2Blob(promptRoot, Encoding.UTF8.GetBytes("You are a test."));
        V2Manifest(promptRoot, Path.Combine("manifests-v2", "ollama.com", "library", "prompted", "latest"),
            "{\"layers\":[" + V2Layer(weights) + "," + V2Layer(prompt, media: OllamaModels.PromptType) + "]}");
        var resolved = OllamaModels.Resolve(V2Opt(promptRoot, "prompted"));
        Eq("You are a test.", resolved.Template, "prompt text");
        Eq(0, resolved.ExtraLayers.Count, "text prompt is not a weight");
    }

    public static void ManifestHardening_LegacyCompatibilityLayerStaysGood()
    {
        var root = Dir("mh-legacy-" + Guid.NewGuid().ToString("N"));
        var bytes = Tiny().Build();
        var hex = V2Blob(root, bytes);
        var modelLayer = V2Layer(hex);
        var inner = "{\"schemaVersion\":2,\"mediaType\":\"" + OllamaModels.LegacyManifestType + "\",\"config\":{\"mediaType\":\"application/vnd.docker.container.image.v1+json\",\"digest\":\"sha256:" + new string('a', 64) + "\",\"size\":3},\"layers\":[" + modelLayer + "]}";
        var legacyHex = V2Blob(root, Encoding.UTF8.GetBytes(inner));
        var outer = "{\"schemaVersion\":2,\"layers\":[" + modelLayer + "," + V2Layer(legacyHex, media: OllamaModels.LegacyManifestType) + "]}";
        V2Manifest(root, Path.Combine("manifests-v2", "ollama.com", "library", "legacy", "latest"), outer);
        var report = RunCheck("", V2Opt(root, "legacy"));
        Eq(CheckStatus.Good, report.Overall, string.Join(" | ", report.Health.Findings.Select(f => f.Code + ":" + f.Severity + ":" + f.Message)) + " || " + string.Join(" | ", report.Checks.Select(c => c.Id + ":" + c.Status + ":" + c.Reason)));
        True(!report.Health.Findings.Any(f => f.Code == "ollama-layer"), "legacy layer stays quiet");
        Eq(1, report.Health.Files.Count, "model file only");
        Eq(bytes.LongLength, report.Health.BytesHashed, "legacy blob is not hashed as a weight");

        var badRoot = Dir("mh-legacy-bad-" + Guid.NewGuid().ToString("N"));
        var badHex = V2Blob(badRoot, bytes);
        var innerBad = "{\"schemaVersion\":2,\"layers\":[" + V2Layer(new string('b', 64)) + "]}";
        var copyHex = V2Blob(badRoot, Encoding.UTF8.GetBytes(innerBad));
        V2Manifest(badRoot, Path.Combine("manifests-v2", "ollama.com", "library", "mismatch", "latest"),
            "{\"layers\":[" + V2Layer(badHex) + "," + V2Layer(copyHex, media: OllamaModels.LegacyManifestType) + "]}");
        var mismatch = RunCheck("", V2Opt(badRoot, "mismatch"));
        True(mismatch.Overall != CheckStatus.Good, "mismatch stayed good");
        True(mismatch.Health.Findings.Any(f => f.Code == "ollama-layer" && f.Severity == Severity.Warning && f.Message.Contains("Layer 2", StringComparison.Ordinal) && f.Message.Contains(copyHex, StringComparison.OrdinalIgnoreCase)),
            string.Join(" | ", mismatch.Health.Findings.Select(f => f.Message)));
    }

    public static void ManifestHardening_ManifestSizeAndLayerCountAreLimited()
    {
        long limit = OllamaNameIndex.MaxManifestBytes;
        var root = Dir("mh-limits-" + Guid.NewGuid().ToString("N"));
        var bytes = Tiny().Build();
        var hex = V2Blob(root, bytes);
        var layer = V2Layer(hex);

        var hugePath = Path.Combine(root, "manifests-v2", "ollama.com", "library", "huge", "latest");
        Directory.CreateDirectory(Path.GetDirectoryName(hugePath)!);
        var huge = new byte[limit + 1];
        huge[0] = (byte)'{';
        for (int i = 1; i < huge.Length - 1; i++) huge[i] = (byte)' ';
        huge[^1] = (byte)'}';
        File.WriteAllBytes(hugePath, huge);
        try
        {
            OllamaModels.Resolve(V2Opt(root, "huge"));
            throw new Exception("oversized manifest was accepted");
        }
        catch (InvalidDataException ex)
        {
            True(ex.Message.Contains(Fmt.ExactBytes(limit), StringComparison.Ordinal), ex.Message);
            True(!ex.Message.Contains("1 MB", StringComparison.Ordinal), ex.Message);
            Eq(1L << 20, limit, "manifest byte limit unchanged");
        }

        var tooMany = new StringBuilder();
        tooMany.Append("{\"layers\":[").Append(layer);
        for (int i = 0; i < OllamaModels.MaxLayers; i++)
            tooMany.Append(',').Append(V2Layer(new string('c', 64), media: OllamaModels.LicenseType));
        tooMany.Append("]}");
        V2Manifest(root, Path.Combine("manifests-v2", "ollama.com", "library", "toomany", "latest"), tooMany.ToString());
        try
        {
            OllamaModels.Resolve(V2Opt(root, "toomany"));
            throw new Exception("too many layers were accepted");
        }
        catch (InvalidDataException ex)
        {
            True(ex.Message.Contains(OllamaModels.MaxLayers.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), ex.Message);
            True(ex.Message.Contains("layers", StringComparison.Ordinal), ex.Message);
        }

        var core = "{\"layers\":[" + layer + "],\"pad\":\"";
        var end = "\"}";
        int pad = (int)limit - Encoding.UTF8.GetByteCount(core) - Encoding.UTF8.GetByteCount(end);
        True(pad > 0, "room to pad");
        var exact = Encoding.UTF8.GetBytes(core + new string('x', pad) + end);
        Eq(limit, (long)exact.Length, "boundary size");
        var exactPath = Path.Combine(root, "manifests-v2", "ollama.com", "library", "exact", "latest");
        Directory.CreateDirectory(Path.GetDirectoryName(exactPath)!);
        File.WriteAllBytes(exactPath, exact);
        var exactReport = RunCheck("", V2Opt(root, "exact"));
        Eq(CheckStatus.Good, exactReport.Overall, string.Join(" | ", exactReport.Checks.Select(c => c.Id + ":" + c.Status + ":" + c.Reason)));

        var boundary = new StringBuilder();
        boundary.Append("{\"layers\":[").Append(layer);
        for (int i = 1; i < OllamaModels.MaxLayers; i++)
            boundary.Append(',').Append(V2Layer(new string('d', 64), media: OllamaModels.LicenseType));
        boundary.Append("]}");
        V2Manifest(root, Path.Combine("manifests-v2", "ollama.com", "library", "boundary", "latest"), boundary.ToString());
        var boundaryReport = RunCheck("", V2Opt(root, "boundary"));
        Eq(CheckStatus.Good, boundaryReport.Overall, string.Join(" | ", boundaryReport.Health.Findings.Select(f => f.Code + ":" + f.Message)));
        Eq(1, boundaryReport.Health.Files.Count, "license layers are not weights");
    }

    public static void ManifestHardening_DirectoryLinksBelowTheModelsRootAreRefused()
    {
        var id = Guid.NewGuid().ToString("N");
        var bytes = Tiny().Build();

        var v2Root = Dir("mh-v2link-" + id);
        var v2Outside = Dir("mh-v2out-" + id);
        var outsideHex = V2Blob(v2Root, bytes);
        V2Manifest(v2Outside, Path.Combine("ollama.com", "library", "linked", "latest"), "{\"layers\":[" + V2Layer(outsideHex) + "]}");
        var legacy = Tiny();
        legacy.Str("general.name", "inside-legacy");
        var legacyHex = V2Blob(v2Root, legacy.Build());
        V2Manifest(v2Root, Path.Combine("manifests", "registry.ollama.ai", "library", "linked", "latest"), "{\"layers\":[" + V2Layer(legacyHex) + "]}");
        ManifestHardeningLinkDirectory(Path.Combine(v2Root, "manifests-v2"), v2Outside);
        ManifestHardeningExpectLink(v2Root, "linked", "'manifests-v2' is a directory link");

        var legacyRoot = Dir("mh-legacy-link-" + id);
        var legacyOutside = Dir("mh-legacy-out-" + id);
        var oldHex = V2Blob(legacyRoot, bytes);
        V2Manifest(legacyOutside, Path.Combine("registry.ollama.ai", "library", "old", "latest"), "{\"layers\":[" + V2Layer(oldHex) + "]}");
        ManifestHardeningLinkDirectory(Path.Combine(legacyRoot, "manifests"), legacyOutside);
        ManifestHardeningExpectLink(legacyRoot, "old", "'manifests' is a directory link");

        var blobRoot = Dir("mh-blobs-" + id);
        var blobOutside = Dir("mh-blobs-out-" + id);
        var blobHex = V2Blob(blobOutside, bytes);
        V2Manifest(blobRoot, Path.Combine("manifests-v2", "ollama.com", "library", "blobbed", "latest"),
            "{\"layers\":[" + V2Layer(blobHex) + "," + V2Layer(blobHex, media: OllamaModels.TemplateType) + "," + V2Layer(blobHex, media: OllamaModels.ProjectorType) + "]}");
        ManifestHardeningLinkDirectory(Path.Combine(blobRoot, "blobs"), Path.Combine(blobOutside, "blobs"));
        ManifestHardeningExpectLink(blobRoot, "blobbed", "'blobs' is a directory link");

        var subRoot = Dir("mh-sub-" + id);
        var subOutside = Dir("mh-sub-out-" + id);
        Directory.CreateDirectory(Path.Combine(subRoot, "manifests-v2"));
        var subHex = V2Blob(subRoot, bytes);
        V2Manifest(subOutside, Path.Combine("library", "nested", "latest"), "{\"layers\":[" + V2Layer(subHex) + "]}");
        ManifestHardeningLinkDirectory(Path.Combine(subRoot, "manifests-v2", "ollama.com"), subOutside);
        ManifestHardeningExpectLink(subRoot, "nested", "'manifests-v2/ollama.com' is a directory link");

        var real = Dir("mh-real-" + id);
        var realHex = V2Blob(real, bytes);
        V2Manifest(real, Path.Combine("manifests-v2", "ollama.com", "library", "rooted", "latest"), "{\"layers\":[" + V2Layer(realHex) + "]}");
        var linkedRoot = Path.Combine(Dir("mh-parent-" + id), "models");
        ManifestHardeningLinkDirectory(linkedRoot, real);
        var linked = RunCheck("", V2Opt(linkedRoot, "rooted"));
        Eq(CheckStatus.Good, linked.Overall, string.Join(" | ", linked.Health.Findings.Select(f => f.Code + ":" + f.Message)) + " || " + string.Join(" | ", linked.Checks.Select(c => c.Id + ":" + c.Status)));
        Eq(bytes.LongLength, linked.Health.BytesHashed, "linked root was read");

        var escapeRoot = Dir("mh-escape-" + id);
        var escapeHex = V2Blob(escapeRoot, bytes);
        var outsideManifest = Path.Combine(Dir("mh-escape-out-" + id), "manifest.json");
        File.WriteAllText(outsideManifest, "{\"layers\":[" + V2Layer(escapeHex) + "]}");
        var manifestLink = Path.Combine(escapeRoot, "manifests-v2", "ollama.com", "library", "escaped", "latest");
        Directory.CreateDirectory(Path.GetDirectoryName(manifestLink)!);
        try { File.CreateSymbolicLink(manifestLink, outsideManifest); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { return; }
        try
        {
            OllamaModels.Resolve(V2Opt(escapeRoot, "escaped"));
            throw new Exception("manifest link to the outside was accepted");
        }
        catch (InvalidDataException ex)
        {
            True(ex.Message.Contains("manifest link", StringComparison.Ordinal), ex.Message);
            True(ex.Message.Contains("outside", StringComparison.Ordinal), ex.Message);
        }
    }

    private static void ManifestHardeningLinkDirectory(string link, string target)
    {
        Directory.CreateDirectory(target);
        var parent = Path.GetDirectoryName(link);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        if (OperatingSystem.IsWindows())
        {
            var start = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c mklink /J \"" + link + "\" \"" + target + "\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var process = Process.Start(start) ?? throw new Exception("could not start mklink");
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new Exception("directory link was not created (" + process.ExitCode + "): " + stderr + " " + stdout);
        }
        else
            Directory.CreateSymbolicLink(link, target);
        var attr = File.GetAttributes(link);
        if ((attr & FileAttributes.ReparsePoint) == 0 || (attr & FileAttributes.Directory) == 0)
            throw new Exception("directory link is not a directory reparse point: " + link);
    }

    private static void ManifestHardeningExpectLink(string root, string model, string marker)
    {
        try
        {
            var resolved = OllamaModels.Resolve(V2Opt(root, model));
            throw new Exception("directory link was followed for " + model + " -> " + resolved.WeightsPath);
        }
        catch (InvalidDataException ex)
        {
            True(ex.Message.Contains(marker, StringComparison.Ordinal), ex.Message);
            True(ex.Message.Contains("not followed", StringComparison.Ordinal), ex.Message);
        }
    }
}

internal static class ManifestHardeningReportChecks
{
    public static bool ModelLayersAreMainOnly(this ModelReport report, string goodHex) =>
        report.Files.Count > 0 && report.Files[0].Path.EndsWith("sha256-" + goodHex, StringComparison.OrdinalIgnoreCase);
}
