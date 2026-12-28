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

    public sealed class Resolved
    {
        public required string WeightsPath { get; init; }
        public required string ApiName { get; init; }
        public string? Template { get; init; }
        public string? System { get; init; }
        public string? ProjectorPath { get; init; }
        public string? SourceRepo { get; init; }
    }

    /// <summary>Maps a name to the manifest path relative to the models directory.</summary>
    public static bool TryMap(string name, out string relativeManifest, out string apiName, out string? hfRepo)
    {
        relativeManifest = "";
        apiName = "";
        hfRepo = null;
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
            relativeManifest = Path.Combine(new[] { "manifests", "hf.co" }.Concat(parts).Append(tag).ToArray());
            apiName = "hf.co/" + string.Join("/", parts) + ":" + tag;
            hfRepo = string.Join("/", parts);
            return true;
        }
        var c = s.LastIndexOf(':');
        var model = s;
        var modelTag = "latest";
        if (c > 0 && c < s.Length - 1) { model = s[..c]; modelTag = s[(c + 1)..]; }
        if (!IsSafeSegment(model) || !IsSafeSegment(modelTag)) return false;
        relativeManifest = Path.Combine("manifests", "registry.ollama.ai", "library", model, modelTag);
        apiName = model + ":" + modelTag;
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

    internal static string NotFoundMessage(string api, IReadOnlyList<string> roots)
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
        return msg.ToString();
    }

    public static Resolved Resolve(CheckOptions options)
    {
        var name = options.OllamaName?.Trim() ?? "";
        if (!TryMap(name, out var relative, out var api, out var repo))
            throw new ArgumentException("The Ollama model name is not one Brain Scan understands. Use NAME, NAME:TAG, or hf.co/USER/REPO:TAG.");
        string? manifest = null;
        string? root = null;
        var roots = Roots(options);
        foreach (var candidate in roots)
        {
            var path = Path.Combine(candidate, relative);
            if (File.Exists(path)) { manifest = path; root = candidate; break; }
        }
        if (manifest is null || root is null)
            throw new FileNotFoundException(NotFoundMessage(api, roots));

        JsonDocument doc;
        try { doc = JsonDocument.Parse(File.ReadAllText(manifest)); }
        catch (Exception ex) when (ex is JsonException or IOException)
        { throw new InvalidDataException("The Ollama manifest for '" + api + "' could not be read."); }
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("layers", out var layers) || layers.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The Ollama manifest for '" + api + "' has no layers.");
            string? weights = null, projector = null, template = null, system = null;
            foreach (var layer in layers.EnumerateArray())
            {
                var path = BlobPath(root, layer, out var media);
                if (path is null || media is null) continue;
                if (media == ModelType) weights = path;
                else if (media == ProjectorType) projector = path;
                else if (media == TemplateType) template = path;
                else if (media == SystemType) system = path;
            }
            if (weights is null)
                throw new FileNotFoundException("Ollama model '" + api + "' has no weight file. The manifest was found, but it lists no model layer.");
            if (!File.Exists(weights))
                throw new FileNotFoundException("Ollama model '" + api + "' has no weight file. The manifest was found, but its model blob (" + Path.GetFileName(weights) + ") is missing.");
            return new Resolved
            {
                WeightsPath = weights,
                ApiName = api,
                ProjectorPath = projector is not null && File.Exists(projector) ? projector : null,
                Template = ReadLayer(template),
                System = ReadLayer(system),
                SourceRepo = repo,
            };
        }
    }

private static bool IsSafeSegment(string seg) =>
        seg.Length > 0 && seg != "." && seg != ".." && !seg.Contains("..", StringComparison.Ordinal)
        && !seg.Contains('/') && !seg.Contains('\\') && !seg.Contains(':') && !seg.Any(char.IsControl);

    private static string? BlobPath(string root, JsonElement layer, out string? media)
    {
        media = null;
        if (!layer.TryGetProperty("mediaType", out var mt) || mt.ValueKind != JsonValueKind.String) return null;
        media = mt.GetString();
        if (!layer.TryGetProperty("digest", out var digestEl) || digestEl.ValueKind != JsonValueKind.String) return null;
        var digest = digestEl.GetString() ?? "";
        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var hex = digest[prefix.Length..];
        if (hex.Length != 64 || !hex.All(Uri.IsHexDigit)) return null;
        return Path.Combine(root, "blobs", "sha256-" + hex.ToLowerInvariant());
    }

    private static string? ReadLayer(string? path)
    {
        if (path is null || !File.Exists(path)) return null;
        try
        {
            const int max = 2 * 1024 * 1024;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            int n = (int)Math.Min(fs.Length, max);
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
        catch (IOException) { return null; }
    }
}
