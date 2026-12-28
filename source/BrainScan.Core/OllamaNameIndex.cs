using System.Text.Json;

namespace BrainScan.Core;

/// <summary>
/// Turns Ollama blob names (sha256-HEX) into the model names that use them, by reading the manifests in the
/// models folder next to the blobs folder. Read-only: it only opens manifest files for reading.
/// </summary>
public sealed class OllamaNameIndex
{
    public const string NotInManifest = "(not in any manifest)";
    private const string DefaultRegistry = "registry.ollama.ai", DefaultNamespace = "library";
    private const long MaxManifestBytes = 1L << 20;

    private readonly object _lock = new();
    private readonly Dictionary<string, Dictionary<string, SortedSet<string>>> _roots =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>True for "sha256-" followed by 64 hex digits. The hex is returned in lower case.</summary>
    public static bool TryParseBlobName(string fileName, out string hex)
    {
        hex = "";
        const string prefix = "sha256-";
        if (fileName.Length != prefix.Length + 64 || !fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var h = fileName[prefix.Length..];
        foreach (var c in h) if (!Uri.IsHexDigit(c)) return false;
        hex = h.ToLowerInvariant();
        return true;
    }

    /// <summary>
    /// For a file named sha256-HEX that sits in a folder called blobs: the names of every model:tag whose manifest
    /// lists it (an empty list when no manifest does). Returns null when the file is not an Ollama blob.
    /// </summary>
    public IReadOnlyList<string>? Lookup(string blobPath)
    {
        string full;
        try { full = Path.GetFullPath(blobPath); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (!TryParseBlobName(Path.GetFileName(full), out var hex)) return null;
        var blobs = Path.GetDirectoryName(full);
        if (blobs is null || !string.Equals(Path.GetFileName(blobs), "blobs", StringComparison.OrdinalIgnoreCase)) return null;
        var root = Path.GetDirectoryName(blobs);
        if (root is null) return null;
        Dictionary<string, SortedSet<string>> map;
        lock (_lock)
        {
            if (!_roots.TryGetValue(root, out map!)) { map = Load(root); _roots[root] = map; }
        }
        return map.TryGetValue(hex, out var set) ? set.ToList() : Array.Empty<string>();
    }

    /// <summary>Short label for tables and progress: the names, or a short blob id for a blob in no manifest.</summary>
    public static string ShortLabel(string path, IReadOnlyList<string>? names)
    {
        var file = Path.GetFileName(path);
        if (names is null) return file;
        if (names.Count > 0) return string.Join(", ", names);
        return (file.Length > 19 ? file[..19] : file) + " " + NotInManifest;
    }

    /// <summary>Label for headers and one-line output: the names plus the real file name.</summary>
    public static string FullLabel(string path, IReadOnlyList<string>? names)
    {
        var file = Path.GetFileName(path);
        if (names is null) return file;
        if (names.Count > 0) return string.Join(", ", names) + " (" + file + ")";
        return file + " " + NotInManifest;
    }

    /// <summary>
    /// Model names from manifest paths under <paramref name="modelsRoot"/>/manifests. Does not read blob files
    /// and does not start Ollama. False when the folder cannot be read. An empty list with true means nothing is installed there.
    /// </summary>
    public static bool TryListModelNames(string modelsRoot, out IReadOnlyList<string> names)
    {
        var found = new List<string>();
        names = found;
        try
        {
            if (string.IsNullOrWhiteSpace(modelsRoot)) return false;
            // A file cannot be listed. A missing folder is an empty install, not a read failure.
            if (File.Exists(modelsRoot)) { names = Array.Empty<string>(); return false; }
            string manifests;
            try { manifests = Path.Combine(modelsRoot, "manifests"); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            { names = Array.Empty<string>(); return false; }
            if (!Directory.Exists(manifests)) return true;
            var eo = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            foreach (var file in Directory.EnumerateFiles(manifests, "*", eo))
            {
                if (found.Count >= 4000) break;
                string rel;
                try { rel = Path.GetRelativePath(manifests, file); }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
                var parts = rel.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                var name = NameFor(parts);
                if (name.Length == 0 || name.Length > 200) continue;
                if (TextSanitizer.ContainsBadControlOrBidi(name, allowNewlines: false)) continue;
                found.Add(name);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            names = Array.Empty<string>();
            return false;
        }
    }

    /// <summary>Same base name first, then close spellings. Exact matches are left out. Never loads a model.</summary>
    public static IReadOnlyList<string> SuggestModelNames(string requested, IEnumerable<string> installed, int limit = 5)
    {
        var result = new List<string>();
        if (limit < 1 || string.IsNullOrWhiteSpace(requested)) return result;
        var want = requested.Trim();
        int wantColon = want.LastIndexOf(':');
        var wantBase = wantColon > 0 ? want[..wantColon] : want;
        var same = new List<string>();
        var close = new List<(int Score, string Name)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in installed)
        {
            if (string.IsNullOrWhiteSpace(raw) || !seen.Add(raw)) continue;
            if (string.Equals(raw, want, StringComparison.OrdinalIgnoreCase)) continue;
            int colon = raw.LastIndexOf(':');
            var baseName = colon > 0 ? raw[..colon] : raw;
            if (string.Equals(baseName, wantBase, StringComparison.OrdinalIgnoreCase))
            {
                same.Add(raw);
                continue;
            }
            int score = Math.Min(EditDistance(want, raw), EditDistance(wantBase, baseName));
            int allowed = Math.Max(2, Math.Min(want.Length, raw.Length) / 4);
            if (score <= allowed) close.Add((score, raw));
        }
        same.Sort(StringComparer.OrdinalIgnoreCase);
        close.Sort((a, b) =>
        {
            int byScore = a.Score.CompareTo(b.Score);
            return byScore != 0 ? byScore : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        });
        foreach (var name in same)
        {
            if (result.Count >= limit) break;
            result.Add(name);
        }
        foreach (var item in close)
        {
            if (result.Count >= limit) break;
            result.Add(item.Name);
        }
        return result;
    }

    private static int EditDistance(string left, string right)
    {
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase)) return 0;
        if (left.Length > 128 || right.Length > 128) return 99;
        var a = left.ToLowerInvariant();
        var b = right.ToLowerInvariant();
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                int del = prev[j] + 1;
                int ins = cur[j - 1] + 1;
                int sub = prev[j - 1] + cost;
                int best = del < ins ? del : ins;
                cur[j] = sub < best ? sub : best;
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>The display name of a manifest file given its path parts under manifests/ (registry, namespace, model, tag).</summary>
    public static string NameFor(IReadOnlyList<string> parts)
    {
        if (parts.Count == 4 && string.Equals(parts[0], DefaultRegistry, StringComparison.OrdinalIgnoreCase)
            && string.Equals(parts[1], DefaultNamespace, StringComparison.OrdinalIgnoreCase))
            return parts[2] + ":" + parts[3];
        return string.Join("/", parts.Take(parts.Count - 1)) + ":" + parts[^1];
    }

    private static Dictionary<string, SortedSet<string>> Load(string root)
    {
        var map = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var manifests = Path.Combine(root, "manifests");
        if (!Directory.Exists(manifests)) return map;
        var eo = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(manifests, "*", eo).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return map; }
        foreach (var file in files)
        {
            var parts = Path.GetRelativePath(manifests, file).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length == 0 || fs.Length > MaxManifestBytes) continue;
                using var doc = JsonDocument.Parse(fs);
                var name = NameFor(parts);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                if (doc.RootElement.TryGetProperty("config", out var cfg)) AddDigest(map, cfg, name);
                if (doc.RootElement.TryGetProperty("layers", out var layers) && layers.ValueKind == JsonValueKind.Array)
                    foreach (var layer in layers.EnumerateArray()) AddDigest(map, layer, name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return map;
    }

    private static void AddDigest(Dictionary<string, SortedSet<string>> map, JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty("digest", out var d) || d.ValueKind != JsonValueKind.String) return;
        var digest = d.GetString() ?? "";
        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return;
        var hex = digest[prefix.Length..].ToLowerInvariant();
        if (hex.Length == 0) return;
        if (!map.TryGetValue(hex, out var set)) map[hex] = set = new SortedSet<string>(StringComparer.Ordinal);
        set.Add(name);
    }
}
