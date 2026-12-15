using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BrainScan.Core;

/// <summary>Per-tensor SHA-256 manifests and known-good comparisons.</summary>
public static class Integrity
{
    public const string ManifestFormat = "brainscan-manifest";

    /// <summary>Builds a manifest (file names only, never full paths). Needs a scan with HashTensors on.</summary>
    public static JsonObject BuildManifest(ModelReport r, string toolVersion)
    {
        if (r.Tensors.Any(t => !t.Missing && t.Sha256 is null))
            throw new InvalidOperationException("Manifest needs a scan with tensor hashing turned on.");
        var files = new JsonArray();
        foreach (var f in r.Files)
            files.Add((JsonNode)new JsonObject { ["name"] = Path.GetFileName(f.Path), ["size"] = f.Length, ["sha256"] = f.Sha256 });
        var tensors = new JsonArray();
        foreach (var t in r.Tensors.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            var dims = new JsonArray();
            foreach (var d in t.Dims) dims.Add((JsonNode)JsonValue.Create(d));
            tensors.Add((JsonNode)new JsonObject
            {
                ["name"] = t.Name, ["type"] = t.Type, ["dims"] = dims, ["bytes"] = t.Bytes, ["sha256"] = t.Sha256,
            });
        }
        return new JsonObject
        {
            ["format"] = ManifestFormat,
            ["version"] = 1,
            ["tool"] = toolVersion,
            ["model"] = r.DisplayName,
            ["model_names"] = new JsonArray(r.ModelNames.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
            ["content_root"] = r.ContentRoot,
            ["tensor_count"] = r.Tensors.Count,
            ["files"] = files,
            ["tensors"] = tensors,
        };
    }

    public sealed record ManifestTensor(string Name, string Type, string Dims, string? Sha256);

    public static Dictionary<string, ManifestTensor> ReadManifest(string path)
    {
        var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException("Manifest is not a JSON object.");
        if ((string?)node["format"] != ManifestFormat) throw new InvalidDataException("This is not a brainscan manifest.");
        var map = new Dictionary<string, ManifestTensor>(StringComparer.Ordinal);
        foreach (var t in node["tensors"] as JsonArray ?? new JsonArray())
        {
            if (t is not JsonObject o) continue;
            var name = (string?)o["name"] ?? throw new InvalidDataException("Manifest tensor without a name.");
            var dims = string.Join("x", (o["dims"] as JsonArray ?? new JsonArray()).Select(d => d?.ToString() ?? "?"));
            map[name] = new ManifestTensor(name, (string?)o["type"] ?? "?", dims, (string?)o["sha256"]);
        }
        return map;
    }

    private static string DimsOf(TensorReport t) => string.Join("x", t.Dims.Select(d => d.ToString(CultureInfo.InvariantCulture)));

    /// <summary>Checks a hashed scan against a manifest and adds findings to the report.</summary>
    public static void Verify(ModelReport r, Dictionary<string, ManifestTensor> manifest)
    {
        int changed = 0, missing = 0, extra = 0, same = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in r.Tensors)
        {
            seen.Add(t.Name);
            if (!manifest.TryGetValue(t.Name, out var m)) { extra++; r.Findings.Add(new(Severity.Bad, "manifest-extra", "This tensor is not in the manifest.", t.Name)); continue; }
            if (m.Type != t.Type || m.Dims != DimsOf(t))
            { changed++; r.Findings.Add(new(Severity.Bad, "manifest-shape", $"Type/shape is {t.Type} {DimsOf(t)} but the manifest says {m.Type} {m.Dims}.", t.Name)); continue; }
            if (!string.Equals(m.Sha256, t.Sha256, StringComparison.OrdinalIgnoreCase))
            { changed++; r.Findings.Add(new(Severity.Bad, "manifest-changed", "Its data differs from the manifest (SHA-256 mismatch). This tensor was changed or damaged.", t.Name)); continue; }
            same++;
        }
        foreach (var name in manifest.Keys.Where(k => !seen.Contains(k)))
        { missing++; r.Findings.Add(new(Severity.Bad, "manifest-missing", "The manifest lists this tensor but the model does not have it.", name)); }
        if (changed + missing + extra == 0)
            r.Findings.Add(new(Severity.Info, "manifest-ok", $"All {same} tensors match the manifest exactly."));
    }

    /// <summary>Compares a scan against a known-good copy and adds findings to <paramref name="r"/>.</summary>
    public static void Compare(ModelReport r, ModelReport reference)
    {
        var refMap = reference.Tensors.GroupBy(t => t.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        int shared = r.Tensors.Count(t => refMap.TryGetValue(t.Name, out var o) && o.Type == t.Type && DimsOf(o) == DimsOf(t));
        bool sameBuild = r.Tensors.Count > 0 && shared >= r.Tensors.Count / 2;
        if (!sameBuild)
        {
            r.Findings.Add(new(Severity.Info, "compare-different", $"The reference ({reference.FullLabel}) is a different quant or model, so byte-for-byte comparison is skipped; weight statistics are compared instead."));
            foreach (var t in r.Tensors)
            {
                if (!refMap.TryGetValue(t.Name, out var o)) continue;
                if (t.OutlierRatio > 0 && o.OutlierRatio > 0 && t.OutlierRatio > 10 * o.OutlierRatio && t.OutlierRatio >= 100)
                    r.Findings.Add(new(Severity.Warning, "compare-outlier", $"Its largest weight is {t.OutlierRatio:N0}x typical, versus {o.OutlierRatio:N0}x in the reference.", t.Name));
                if (t.NaNCount + t.InfCount > 0 && o.NaNCount + o.InfCount == 0)
                    r.Findings.Add(new(Severity.Bad, "compare-nan", "Has NaN/Inf values that the reference does not have.", t.Name));
            }
            return;
        }

        int changed = 0, same = 0;
        foreach (var t in r.Tensors)
        {
            if (!refMap.TryGetValue(t.Name, out var o))
            { r.Findings.Add(new(Severity.Warning, "compare-extra", "Not present in the reference copy.", t.Name)); continue; }
            if (o.Type != t.Type || DimsOf(o) != DimsOf(t))
            { r.Findings.Add(new(Severity.Warning, "compare-shape", $"Is {t.Type} {DimsOf(t)} here but {o.Type} {DimsOf(o)} in the reference.", t.Name)); continue; }
            if (t.Sha256 is null || o.Sha256 is null) continue;
            if (!string.Equals(t.Sha256, o.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                changed++;
                r.Findings.Add(new(Severity.Bad, "compare-changed", $"Its data differs from the reference copy (outlier ratio {t.OutlierRatio:N0}x here vs {o.OutlierRatio:N0}x there).", t.Name));
            }
            else same++;
        }
        foreach (var name in refMap.Keys.Where(k => !r.Tensors.Any(t => t.Name == k)))
            r.Findings.Add(new(Severity.Bad, "compare-missing", "Present in the reference copy but missing here.", name));
        if (changed == 0) r.Findings.Add(new(Severity.Info, "compare-same", $"{same} tensors are byte-identical to the reference copy."));
    }
}
