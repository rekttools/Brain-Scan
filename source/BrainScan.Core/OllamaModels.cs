using System.Text;
using System.Text.Json;

namespace BrainScan.Core;

/// <summary>Reads one Ollama manifest and the blob files it names. Never lists a directory.</summary>
public static class OllamaModels
{
    public const string ModelType = "application/vnd.ollama.image.model";
    public const string ProjectorType = "application/vnd.ollama.image.projector";
    public const string TemplateType = "application/vnd.ollama.image.template";
    public const string SystemType = "application/vnd.ollama.image.system";
    public const string ParamsType = "application/vnd.ollama.image.params";
    public const string LicenseType = "application/vnd.ollama.image.license";

    public const string V2Host = "ollama.com";
    public const string LegacyHost = "registry.ollama.ai";

    /// <summary>One model-layer blob. Projector layers are not model parts.</summary>
    public sealed class ModelLayer
    {
        public required string Path { get; init; }
        public string? From { get; init; }
        public long? Size { get; init; }
    }

    public sealed class Resolved
    {
        public required string WeightsPath { get; init; }
        public required string ApiName { get; init; }
        public string? Template { get; init; }
        public string? System { get; init; }
        public string? ProjectorPath { get; init; }
        public string? SourceRepo { get; init; }
        /// <summary>Every model layer, in part order. One entry for an ordinary model.</summary>
        public IReadOnlyList<ModelLayer> ModelLayers { get; init; } = Array.Empty<ModelLayer>();
        /// <summary>Distinct template layers, first one first.</summary>
        public IReadOnlyList<string> Templates { get; init; } = Array.Empty<string>();
        /// <summary>Distinct system layers, first one first.</summary>
        public IReadOnlyList<string> Systems { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// Maps a name to the legacy manifest path relative to the models directory.
    /// The legacy path is what older callers assert. <see cref="Resolve"/> also searches manifests-v2 first.
    /// </summary>
    public static bool TryMap(string name, out string relativeManifest, out string apiName, out string? hfRepo)
    {
        relativeManifest = "";
        apiName = "";
        hfRepo = null;
        if (!TryParse(name, out var parsed)) return false;
        relativeManifest = parsed.LegacyRelative;
        apiName = parsed.ApiName;
        hfRepo = parsed.HfRepo;
        return true;
    }

    /// <summary>Legacy path plus the manifests-v2 path, v2 first.</summary>
    public static bool TryMapAll(string name, out string apiName, out string? hfRepo, out IReadOnlyList<string> relativeManifests)
    {
        apiName = "";
        hfRepo = null;
        relativeManifests = Array.Empty<string>();
        if (!TryParse(name, out var parsed)) return false;
        apiName = parsed.ApiName;
        hfRepo = parsed.HfRepo;
        relativeManifests = parsed.Relatives;
        return true;
    }

    public static IReadOnlyList<string> Roots(CheckOptions options) =>
        SystemdModels.Discover(
            options.OllamaModelsDir,
            Environment.GetEnvironmentVariable("OLLAMA_MODELS"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            SystemdModels.ReadCapped,
            SystemdModels.ListDropIns,
            includeLinuxDefaults: OperatingSystem.IsLinux(),
            probeSystemd: OperatingSystem.IsLinux());

    internal static string NotFoundMessage(string api, IReadOnlyList<string> roots, IReadOnlyList<string>? tried = null)
    {
        var where = roots.Count == 0 ? "(none)" : string.Join("; ", roots);
        var msg = new StringBuilder();
        msg.Append("Ollama model '").Append(api).Append("' was not found. Searched: ").Append(where).Append('.');
        var names = new List<string>();
        foreach (var root in roots)
        {
            if (OllamaNameIndex.TryListModelNames(root, out var listed))
                names.AddRange(listed);
        }
        var suggestions = OllamaNameIndex.SuggestModelNames(api, names);
        if (suggestions.Count > 0)
        {
            msg.AppendLine();
            msg.Append("Closest installed models:");
            foreach (var name in suggestions)
            {
                msg.AppendLine();
                msg.Append("  ").Append(name);
            }
        }
        else
        {
            msg.AppendLine();
            msg.Append("Run 'ollama list' to see installed models.");
        }
        if (tried is { Count: > 0 })
        {
            msg.AppendLine();
            msg.Append("Tried:");
            foreach (var path in tried)
            {
                msg.AppendLine();
                msg.Append("  ").Append(path);
            }
        }
        return msg.ToString();
    }

    public static Resolved Resolve(CheckOptions options)
    {
        var name = options.OllamaName?.Trim() ?? "";
        if (!TryParse(name, out var parsed))
            throw new ArgumentException("The Ollama model name is not one Brain Scan understands. Use NAME, NAME:TAG, or hf.co/USER/REPO:TAG.");
        string? manifest = null;
        string? root = null;
        var roots = Roots(options);
        var tried = new List<string>();
        foreach (var candidate in roots)
        {
            foreach (var relative in parsed.Relatives)
            {
                var path = Path.Combine(candidate, relative);
                tried.Add(path);
                if (manifest is null && File.Exists(path)) { manifest = path; root = candidate; }
            }
        }
        if (manifest is null || root is null)
            throw new FileNotFoundException(NotFoundMessage(parsed.ApiName, roots, tried));

        JsonDocument doc;
        try { doc = JsonDocument.Parse(File.ReadAllText(manifest)); }
        catch (Exception ex) when (ex is JsonException or IOException)
        { throw new InvalidDataException("The Ollama manifest for '" + parsed.ApiName + "' could not be read."); }
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("layers", out var layers) || layers.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The Ollama manifest for '" + parsed.ApiName + "' has no layers.");
            var models = new List<ModelLayer>();
            string? projector = null;
            var templates = new List<string>();
            var systems = new List<string>();
            foreach (var layer in layers.EnumerateArray())
            {
                if (!layer.TryGetProperty("mediaType", out var mt) || mt.ValueKind != JsonValueKind.String) continue;
                var media = mt.GetString();
                if (media is null) continue;
                string? from = null;
                if (layer.TryGetProperty("from", out var fromEl) && fromEl.ValueKind == JsonValueKind.String)
                    from = fromEl.GetString();
                long? size = null;
                if (layer.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var sz)) size = sz;
                bool isModel = media == ModelType;
                if (!TryBlobPath(root, layer, out var blob))
                {
                    if (isModel)
                        throw new InvalidDataException("Ollama model '" + parsed.ApiName + "' has a model layer" + NameBit(from) + " with a digest Brain Scan cannot use.");
                    continue;
                }
                if (isModel)
                {
                    if (!File.Exists(blob))
                    {
                        var label = string.IsNullOrEmpty(from) ? Path.GetFileName(blob) : Path.GetFileName(from);
                        throw new FileNotFoundException("Ollama model '" + parsed.ApiName + "' is missing part " + label + ".");
                    }
                    models.Add(new ModelLayer { Path = blob, From = from, Size = size });
                }
                else if (media == ProjectorType)
                {
                    if (File.Exists(blob)) projector = blob;
                }
                else if (media == TemplateType)
                    AddDistinct(templates, ReadLayer(blob));
                else if (media == SystemType)
                    AddDistinct(systems, ReadLayer(blob));
            }
            if (models.Count == 0)
                throw new FileNotFoundException("Ollama model '" + parsed.ApiName + "' has no weight file. The manifest was found, but it lists no model layer.");
            var ordered = OrderModelLayers(parsed.ApiName, models);
            return new Resolved
            {
                WeightsPath = ordered[0].Path,
                ApiName = parsed.ApiName,
                ProjectorPath = projector,
                Template = templates.Count > 0 ? templates[0] : null,
                System = systems.Count > 0 ? systems[0] : null,
                SourceRepo = parsed.HfRepo,
                ModelLayers = ordered,
                Templates = templates,
                Systems = systems,
            };
        }
    }

    private static List<ModelLayer> OrderModelLayers(string api, List<ModelLayer> layers)
    {
        var named = new List<(ModelLayer Layer, SplitSet.SplitName Name)>();
        var unnamed = new List<ModelLayer>();
        foreach (var layer in layers)
        {
            var sn = string.IsNullOrEmpty(layer.From) ? null : SplitSet.Parse(Path.GetFileName(layer.From));
            if (sn is null) unnamed.Add(layer);
            else named.Add((layer, sn));
        }
        if (named.Count == 0) return layers;

        int count = named[0].Name.Count;
        if (named.Any(n => n.Name.Count != count))
            throw new InvalidDataException("Ollama model '" + api + "' lists parts that disagree about how many parts the model has.");

        var byNo = new Dictionary<int, ModelLayer>();
        foreach (var (layer, sn) in named)
        {
            if (byNo.ContainsKey(sn.Number))
                throw new InvalidDataException("Ollama model '" + api + "' lists part " + sn.Number.ToString() + " more than once.");
            byNo[sn.Number] = layer;
        }
        var missing = new List<int>();
        for (int i = 1; i <= count; i++)
            if (!byNo.ContainsKey(i)) missing.Add(i);

        if (missing.Count > 0 && unnamed.Count == missing.Count && layers.Count == count)
        {
            for (int i = 0; i < missing.Count; i++) byNo[missing[i]] = unnamed[i];
            missing.Clear();
        }
        if (missing.Count > 0)
        {
            int n = missing[0];
            var sample = named[0].Name;
            var file = sample.Stem + "-" + n.ToString("D5") + "-of-" + count.ToString("D5") + sample.Extension;
            throw new FileNotFoundException("Ollama model '" + api + "' is missing part " + file + ".");
        }
        if (unnamed.Count > 0 && layers.Count != count)
            throw new InvalidDataException("Ollama model '" + api + "' lists model layers that do not match its part names.");

        var ordered = new List<ModelLayer>(count);
        for (int i = 1; i <= count; i++) ordered.Add(byNo[i]);
        return ordered;
    }

    private static string NameBit(string? from) => string.IsNullOrEmpty(from) ? "" : " (" + from + ")";

    private static void AddDistinct(List<string> list, string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (!list.Contains(text)) list.Add(text);
    }

    private static bool IsSafeSegment(string seg) =>
        seg.Length > 0 && seg != "." && seg != ".." && !seg.Contains("..", StringComparison.Ordinal)
        && !seg.Contains('/') && !seg.Contains('\\') && !seg.Contains(':') && !seg.Any(char.IsControl);

    private static bool IsOfficialHost(string host) =>
        host.Equals(V2Host, StringComparison.OrdinalIgnoreCase) || host.Equals(LegacyHost, StringComparison.OrdinalIgnoreCase);

    private readonly record struct ParsedName(string ApiName, string? HfRepo, string LegacyRelative, IReadOnlyList<string> Relatives);

    private static bool TryParse(string name, out ParsedName parsed)
    {
        parsed = default;
        var s = name.Trim().Trim('/');
        if (s.Length == 0) return false;
        const string hf = "hf.co/";
        if (s.StartsWith(hf, StringComparison.OrdinalIgnoreCase))
        {
            var rest = s[hf.Length..];
            if (rest.Contains('\\')) return false;
            var colon = rest.LastIndexOf(':');
            var tag = "latest";
            if (colon > 0 && colon < rest.Length - 1) { tag = rest[(colon + 1)..]; rest = rest[..colon]; }
            var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !IsSafeSegment(tag) || parts.Any(p => !IsSafeSegment(p))) return false;
            var legacy = Path.Combine(new[] { "manifests", "hf.co" }.Concat(parts).Append(tag).ToArray());
            var v2 = Path.Combine(new[] { "manifests-v2", "hf.co" }.Concat(parts).Append(tag).ToArray());
            parsed = new ParsedName("hf.co/" + string.Join("/", parts) + ":" + tag, string.Join("/", parts), legacy, new[] { v2, legacy });
            return true;
        }

        var c = s.LastIndexOf(':');
        var model = s;
        var modelTag = "latest";
        if (c > 0 && c < s.Length - 1) { model = s[..c]; modelTag = s[(c + 1)..]; }
        if (model.Contains('\\')) return false;
        var segs = model.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length == 0 || !IsSafeSegment(modelTag) || segs.Any(p => !IsSafeSegment(p))) return false;

        string ns, modelName;
        bool official;
        string? customHost = null;
        if (segs.Length >= 3 && IsOfficialHost(segs[0]))
        {
            if (segs.Length != 3) return false;
            ns = segs[1];
            modelName = segs[2];
            official = true;
        }
        else if (segs.Length == 1)
        {
            ns = "library";
            modelName = segs[0];
            official = true;
        }
        else if (segs.Length == 2 && !segs[0].Contains('.'))
        {
            ns = segs[0];
            modelName = segs[1];
            official = true;
        }
        else if (segs.Length == 3 && segs[0].Contains('.'))
        {
            customHost = segs[0];
            ns = segs[1];
            modelName = segs[2];
            official = false;
        }
        else return false;

        if (official)
        {
            var v2 = Path.Combine("manifests-v2", V2Host, ns, modelName, modelTag);
            var legacy = Path.Combine("manifests", LegacyHost, ns, modelName, modelTag);
            bool library = ns.Equals("library", StringComparison.OrdinalIgnoreCase);
            var api = library ? modelName + ":" + modelTag : ns + "/" + modelName + ":" + modelTag;
            parsed = new ParsedName(api, null, legacy, new[] { v2, legacy });
            return true;
        }

        var customV2 = Path.Combine("manifests-v2", customHost!, ns, modelName, modelTag);
        var customLegacy = Path.Combine("manifests", customHost!, ns, modelName, modelTag);
        parsed = new ParsedName(customHost + "/" + ns + "/" + modelName + ":" + modelTag, null, customLegacy, new[] { customV2, customLegacy });
        return true;
    }

    private static bool TryBlobPath(string root, JsonElement layer, out string path)
    {
        path = "";
        if (!layer.TryGetProperty("digest", out var digestEl) || digestEl.ValueKind != JsonValueKind.String) return false;
        var digest = digestEl.GetString() ?? "";
        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var hex = digest[prefix.Length..];
        if (hex.Length != 64 || !hex.All(Uri.IsHexDigit)) return false;
        path = Path.Combine(root, "blobs", "sha256-" + hex.ToLowerInvariant());
        return true;
    }

    private static string? ReadLayer(string? path)
    {
        if (path is null || !File.Exists(path)) return null;
        try
        {
            const long max = 32L * 1024 * 1024;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length > max)
                throw new InvalidDataException("Ollama template or system layer is too large to read (" + Path.GetFileName(path) + ").");
            int n = (int)fs.Length;
            var buf = new byte[n];
            int got = 0;
            while (got < n)
            {
                int k = fs.Read(buf, got, n - got);
                if (k == 0) break;
                got += k;
            }
            return Encoding.UTF8.GetString(buf, 0, got);
        }
        catch (InvalidDataException) { throw; }
        catch (IOException) { return null; }
    }
}
