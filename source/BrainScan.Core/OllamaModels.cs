using System.Globalization;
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
    public const string PromptType = "application/vnd.ollama.image.prompt";
    public const string MessagesType = "application/vnd.ollama.image.messages";
    /// <summary>Legacy compatibility layer. Its blob is a copy of an older manifest, not model weights.</summary>
    public const string LegacyManifestType = "application/vnd.docker.distribution.manifest.v2+json";
    /// <summary>Manifests with more layers than this are refused. The byte cap is <see cref="OllamaNameIndex.MaxManifestBytes"/>.</summary>
    public const int MaxLayers = 1024;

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
        /// <summary>Layers that are not part of the main model and whose blobs are GGUF files. Scanned on their own.</summary>
        public IReadOnlyList<ExtraLayer> ExtraLayers { get; init; } = Array.Empty<ExtraLayer>();
        /// <summary>Layers that were not scanned. Each entry is one warning sentence.</summary>
        public IReadOnlyList<string> UnscannedLayerNotes { get; init; } = Array.Empty<string>();
    }

    /// <summary>One extra GGUF layer, outside the main model's part order.</summary>
    public sealed class ExtraLayer
    {
        public required string Path { get; init; }
        public required int Position { get; init; }
        /// <summary>Sanitized digest text, or "no digest".</summary>
        public required string Label { get; init; }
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
                // A directory link on the current layout is an error. Do not fall through to an older manifest.
                if (RequireStorePath(candidate, path, parsed.ApiName, manifestFile: true) == StorePath.Missing) continue;
                manifest = path;
                root = candidate;
                break;
            }
            if (manifest is not null) break;
        }
        if (manifest is null || root is null)
            throw new FileNotFoundException(NotFoundMessage(parsed.ApiName, roots, tried));

        var manifestBytes = ReadManifestBytes(manifest, parsed.ApiName);
        JsonDocument doc;
        try { doc = JsonDocument.Parse(manifestBytes); }
        catch (Exception ex) when (ex is JsonException or IOException)
        { throw new InvalidDataException("The Ollama manifest for '" + parsed.ApiName + "' could not be read."); }
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("layers", out var layers) || layers.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The Ollama manifest for '" + parsed.ApiName + "' has no layers.");
            if (layers.GetArrayLength() > MaxLayers)
                throw new InvalidDataException("The Ollama manifest for '" + parsed.ApiName + "' has more than " + MaxLayers.ToString(CultureInfo.InvariantCulture) + " layers.");
            var models = new List<ModelLayer>();
            var extras = new List<ExtraLayer>();
            var notes = new List<string>();
            string? projector = null;
            var templates = new List<string>();
            var systems = new List<string>();
            int position = 0;
            foreach (var layer in layers.EnumerateArray())
            {
                position++;
                if (layer.ValueKind != JsonValueKind.Object)
                {
                    notes.Add(LayerNote(position, "no digest", "is not a layer object and was not scanned"));
                    continue;
                }
                string? media = null;
                if (layer.TryGetProperty("mediaType", out var mt) && mt.ValueKind == JsonValueKind.String)
                    media = mt.GetString();
                if (string.IsNullOrEmpty(media))
                {
                    ConsiderGeneric(root, parsed.ApiName, layer, position, missingType: true, extras, notes);
                    continue;
                }
                if (media == ModelType)
                    HandleModel(root, parsed.ApiName, layer, models);
                else if (media == ProjectorType)
                    projector = HandleProjector(root, parsed.ApiName, layer, position, projector, notes);
                else if (media == TemplateType)
                    HandleText(root, parsed.ApiName, layer, position, "template", templates, notes);
                else if (media == SystemType)
                    HandleText(root, parsed.ApiName, layer, position, "system", systems, notes);
                else if (media == ParamsType)
                    NoteIfBlobUnusable(root, parsed.ApiName, layer, position, "params", notes, out _);
                else if (media == LicenseType)
                    NoteIfBlobUnusable(root, parsed.ApiName, layer, position, "license", notes, out _);
                else if (media == PromptType)
                    HandlePrompt(root, parsed.ApiName, layer, position, "prompt", templates, extras, notes);
                else if (media == MessagesType)
                    HandlePrompt(root, parsed.ApiName, layer, position, "messages", systems, extras, notes);
                else if (media == LegacyManifestType)
                    HandleLegacyManifest(root, parsed.ApiName, layer, position, layers, notes);
                else
                    ConsiderGeneric(root, parsed.ApiName, layer, position, missingType: false, extras, notes);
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
                ExtraLayers = extras,
                UnscannedLayerNotes = notes,
            };
        }
    }

    /// <summary>
    /// Scans extra GGUF layers on their own and records warnings for layers that were not scanned.
    /// Model part order is unchanged. A worse finding already on the report stays worse.
    /// </summary>
    internal static void IncludeExtraLayers(ModelReport health, Resolved resolved, ScanOptions? user, CancellationToken ct)
    {
        var scanned = new List<string>();
        var unscanned = new List<string>(resolved.UnscannedLayerNotes);
        if (resolved.ExtraLayers.Count > 0)
        {
            user ??= new ScanOptions();
            var scan = new ScanOptions
            {
                HashFiles = true,
                FollowSplits = false,
                WarnRatio = user.WarnRatio,
                OutlierMinAbs = user.OutlierMinAbs,
                BadRatio = user.BadRatio,
                MinElementsForOutlier = user.MinElementsForOutlier,
                ZeroBlockWarnFraction = user.ZeroBlockWarnFraction,
                TailZeroWarnBytes = user.TailZeroWarnBytes,
                TailZeroBadBytes = user.TailZeroBadBytes,
                FullyZeroTensorsBad = user.FullyZeroTensorsBad,
                NameIndex = user.NameIndex,
            };
            foreach (var layer in resolved.ExtraLayers)
            {
                ct.ThrowIfCancellationRequested();
                var label = "layer " + layer.Position.ToString(CultureInfo.InvariantCulture) + " (" + layer.Label + ")";
                try
                {
                    var extra = HealthScanner.Scan(layer.Path, scan, progress: null, ct);
                    foreach (var file in extra.Files) health.Files.Add(file);
                    health.BytesHashed += extra.BytesHashed;
                    health.BytesRead += extra.BytesRead;
                    foreach (var finding in extra.Findings)
                    {
                        if (finding.Severity == Severity.Info || finding.Code == "split-summary") continue;
                        health.Findings.Add(finding);
                    }
                    scanned.Add(label);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException)
                {
                    var note = "Layer " + layer.Position.ToString(CultureInfo.InvariantCulture) + " (" + layer.Label + ") could not be scanned.";
                    unscanned.Add(note);
                    health.Add(Severity.Warning, "ollama-layer", note);
                }
            }
        }
        foreach (var note in resolved.UnscannedLayerNotes)
            health.Add(Severity.Warning, "ollama-layer", note);
        if (scanned.Count == 0 && unscanned.Count == 0) return;
        RewriteCoverage(health, scanned, unscanned);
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

    private enum StorePath { Missing, Ready }

    private static StorePath RequireStorePath(string root, string path, string api, bool manifestFile)
    {
        if (!TryInspectStorePath(root, path, api, manifestFile, out var rejection))
        {
            if (rejection is not null) throw new InvalidDataException(rejection);
            return StorePath.Missing;
        }
        return StorePath.Ready;
    }

    /// <summary>
    /// True when every component below the models root exists and is safe to open.
    /// A directory link sets <paramref name="rejection"/> and returns false. A missing component returns false with no rejection.
    /// The models root itself may be a link. This does not read file contents.
    /// </summary>
    private static bool TryInspectStorePath(string root, string path, string api, bool manifestFile, out string? rejection)
    {
        rejection = null;
        string rootFull;
        string full;
        try
        {
            rootFull = Path.GetFullPath(root);
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            rejection = "Ollama model '" + api + "' path could not be used.";
            return false;
        }
        var rel = Path.GetRelativePath(rootFull, full);
        if (EscapesRoot(rel))
        {
            rejection = "Ollama model '" + api + "' path is outside the models folder.";
            return false;
        }
        var parts = rel.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        var current = rootFull;
        for (int i = 0; i < parts.Length; i++)
        {
            current = Path.Combine(current, parts[i]);
            FileAttributes attr;
            try { attr = File.GetAttributes(current); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                rejection = "Ollama model '" + api + "' could not be read at '" + DisplayRel(rootFull, current) + "'.";
                return false;
            }
            bool last = i == parts.Length - 1;
            bool reparse = (attr & FileAttributes.ReparsePoint) != 0;
            bool directory = (attr & FileAttributes.Directory) != 0;
            if (reparse && directory)
            {
                rejection = "Ollama model '" + api + "' cannot be read because '" + DisplayRel(rootFull, current) + "' is a directory link. Directory links below the models folder are not followed.";
                return false;
            }
            if (reparse && !directory && !last)
            {
                rejection = "Ollama model '" + api + "' cannot be read because '" + DisplayRel(rootFull, current) + "' is a link. Directory links below the models folder are not followed.";
                return false;
            }
            if (reparse && !directory && last && manifestFile)
            {
                if (!ManifestLinkStaysInside(rootFull, current, out var why))
                {
                    rejection = "Ollama model '" + api + "' cannot be read because the manifest link " + why;
                    return false;
                }
            }
        }
        return true;
    }

    private static bool EscapesRoot(string rel) =>
        rel == ".."
        || rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
        || rel.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
        || Path.IsPathRooted(rel);

    private static string DisplayRel(string rootFull, string current)
    {
        var rel = Path.GetRelativePath(rootFull, current).Replace('\\', '/');
        var clean = TextSanitizer.Clean(rel);
        if (clean.Length > 180) clean = clean[..180];
        return clean;
    }

    private static bool ManifestLinkStaysInside(string rootFull, string linkPath, out string why)
    {
        why = "could not be resolved inside the models folder.";
        FileSystemInfo? target;
        try { target = File.ResolveLinkTarget(linkPath, returnFinalTarget: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
        if (target is null) return false;
        string targetFull;
        try { targetFull = Path.GetFullPath(target.FullName); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }
        if ((target.Attributes & FileAttributes.Directory) != 0)
        {
            why = "points at a directory.";
            return false;
        }
        if (!TryBaseRoot(rootFull, targetFull, out var baseRoot))
        {
            why = "points outside the models folder.";
            return false;
        }
        if (!TargetHasNoDirectoryLink(baseRoot, targetFull))
        {
            why = "crosses a directory link below the models folder.";
            return false;
        }
        return true;
    }

    private static bool TryBaseRoot(string rootFull, string targetFull, out string baseRoot)
    {
        baseRoot = rootFull;
        if (IsUnder(rootFull, targetFull)) return true;
        try
        {
            var resolved = File.ResolveLinkTarget(rootFull, returnFinalTarget: true);
            if (resolved is null) return false;
            var real = Path.GetFullPath(resolved.FullName);
            if (!IsUnder(real, targetFull)) return false;
            baseRoot = real;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool TargetHasNoDirectoryLink(string baseRoot, string targetFull)
    {
        var rel = Path.GetRelativePath(baseRoot, targetFull);
        if (EscapesRoot(rel)) return false;
        var parts = rel.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        var current = baseRoot;
        for (int i = 0; i < parts.Length; i++)
        {
            current = Path.Combine(current, parts[i]);
            FileAttributes attr;
            try { attr = File.GetAttributes(current); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
            bool directory = (attr & FileAttributes.Directory) != 0;
            if ((attr & FileAttributes.ReparsePoint) != 0 && (directory || i < parts.Length - 1)) return false;
        }
        return parts.Length > 0;
    }

    private static bool IsUnder(string rootFull, string candidate)
    {
        var root = Path.GetFullPath(rootFull);
        var full = Path.GetFullPath(candidate);
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(full, root, cmp)) return true;
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, cmp);
    }

    private static byte[] ReadManifestBytes(string path, string api)
    {
        long limit = OllamaNameIndex.MaxManifestBytes;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length > limit)
            throw new InvalidDataException("The Ollama manifest for '" + api + "' is larger than " + Fmt.ExactBytes(limit) + ".");
        int n = (int)fs.Length;
        var buf = new byte[n];
        int got = 0;
        while (got < n)
        {
            int k = fs.Read(buf, got, n - got);
            if (k == 0) break;
            got += k;
        }
        if (got != n) Array.Resize(ref buf, got);
        return buf;
    }

    private static bool TryReadBounded(string path, long limit, out byte[] data)
    {
        data = Array.Empty<byte>();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length > limit) return false;
            int n = (int)fs.Length;
            var buf = new byte[n];
            int got = 0;
            while (got < n)
            {
                int k = fs.Read(buf, got, n - got);
                if (k == 0) break;
                got += k;
            }
            if (got != n) return false;
            data = buf;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void HandleModel(string root, string api, JsonElement layer, List<ModelLayer> models)
    {
        var from = FromOf(layer);
        var size = SizeOf(layer);
        if (!TryBlobPath(root, layer, out var blob))
            throw new InvalidDataException("Ollama model '" + api + "' has a model layer" + NameBit(from) + " with a digest Brain Scan cannot use.");
        if (RequireStorePath(root, blob, api, manifestFile: false) == StorePath.Missing)
        {
            var label = string.IsNullOrEmpty(from) ? Path.GetFileName(blob) : Path.GetFileName(from);
            throw new FileNotFoundException("Ollama model '" + api + "' is missing part " + label + ".");
        }
        models.Add(new ModelLayer { Path = blob, From = from, Size = size });
    }

    private static string? HandleProjector(string root, string api, JsonElement layer, int position, string? current, List<string> notes)
    {
        if (!NoteIfBlobUnusable(root, api, layer, position, "projector", notes, out var blob)) return current;
        if (File.Exists(blob)) return blob;
        notes.Add(LayerNote(position, "projector, " + DigestLabel(layer), "blob is missing and was not scanned"));
        return current;
    }

    private static void HandleText(string root, string api, JsonElement layer, int position, string type, List<string> texts, List<string> notes)
    {
        if (!NoteIfBlobUnusable(root, api, layer, position, type, notes, out var blob)) return;
        if (!File.Exists(blob))
        {
            notes.Add(LayerNote(position, type + ", " + DigestLabel(layer), "blob is missing and was not scanned"));
            return;
        }
        AddDistinct(texts, ReadLayer(blob));
    }

    private static void HandlePrompt(string root, string api, JsonElement layer, int position, string type, List<string> templates, List<ExtraLayer> extras, List<string> notes)
    {
        if (!NoteIfBlobUnusable(root, api, layer, position, type, notes, out var blob)) return;
        if (HealthScanner.LooksLikeGguf(blob))
        {
            extras.Add(new ExtraLayer { Path = blob, Position = position, Label = DigestLabel(layer) });
            return;
        }
        if (TryReadSimpleText(blob, out var text))
        {
            AddDistinct(templates, text);
            return;
        }
        notes.Add(LayerNote(position, type + ", " + DigestLabel(layer), "could not be read as text and was not scanned"));
    }

    private static void HandleLegacyManifest(string root, string api, JsonElement layer, int position, JsonElement outerLayers, List<string> notes)
    {
        const string type = "legacy compatibility";
        if (!TryBlobPath(root, layer, out var blob))
        {
            notes.Add(LayerNote(position, type + ", " + DigestLabel(layer), "is a legacy manifest with no usable digest and was not scanned"));
            return;
        }
        if (RequireStorePath(root, blob, api, manifestFile: false) == StorePath.Missing)
        {
            notes.Add(LayerNote(position, type + ", " + DigestLabel(layer), "is a legacy manifest whose blob is missing and was not scanned"));
            return;
        }
        if (!LegacyManifestMatches(blob, outerLayers))
            notes.Add(LayerNote(position, type + ", " + DigestLabel(layer), "is a legacy manifest that does not match this model and was not scanned"));
    }

    /// <summary>
    /// Records a warning when a known layer has no usable digest or its blob is not in the store.
    /// A directory link still throws. Returns true when the blob path is safe to open.
    /// </summary>
    private static bool NoteIfBlobUnusable(string root, string api, JsonElement layer, int position, string type, List<string> notes, out string blob)
    {
        if (!TryBlobPath(root, layer, out blob))
        {
            notes.Add(LayerNote(position, type + ", " + DigestLabel(layer), "has no usable digest and was not scanned"));
            return false;
        }
        if (RequireStorePath(root, blob, api, manifestFile: false) == StorePath.Missing)
        {
            notes.Add(LayerNote(position, type + ", " + DigestLabel(layer), "blob is missing and was not scanned"));
            return false;
        }
        return true;
    }

    private static void ConsiderGeneric(string root, string api, JsonElement layer, int position, bool missingType, List<ExtraLayer> extras, List<string> notes)
    {
        string kind = missingType ? "has no media type" : "has an unrecognized media type";
        if (!TryBlobPath(root, layer, out var blob))
        {
            notes.Add(LayerNote(position, DigestLabel(layer), kind + " and no usable digest and was not scanned"));
            return;
        }
        if (RequireStorePath(root, blob, api, manifestFile: false) == StorePath.Missing)
        {
            notes.Add(LayerNote(position, DigestLabel(layer), kind + " and its blob is missing and was not scanned"));
            return;
        }
        if (!HealthScanner.LooksLikeGguf(blob))
        {
            notes.Add(LayerNote(position, DigestLabel(layer), kind + " and is not a GGUF file and was not scanned"));
            return;
        }
        extras.Add(new ExtraLayer { Path = blob, Position = position, Label = DigestLabel(layer) });
    }

    private static bool LegacyManifestMatches(string path, JsonElement outerLayers)
    {
        if (!TryReadBounded(path, OllamaNameIndex.MaxManifestBytes, out var bytes)) return false;
        JsonDocument inner;
        try { inner = JsonDocument.Parse(bytes); }
        catch (JsonException) { return false; }
        using (inner)
        {
            if (inner.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (!inner.RootElement.TryGetProperty("layers", out var layers) || layers.ValueKind != JsonValueKind.Array) return false;
            foreach (var layer in layers.EnumerateArray())
            {
                if (layer.ValueKind != JsonValueKind.Object) return false;
                if (!layer.TryGetProperty("digest", out var digest) || digest.ValueKind != JsonValueKind.String) return false;
                if (!layer.TryGetProperty("mediaType", out var media) || media.ValueKind != JsonValueKind.String) return false;
                if (!OuterHasLayer(outerLayers, digest.GetString() ?? "", media.GetString() ?? "")) return false;
            }
            return true;
        }
    }

    private static bool OuterHasLayer(JsonElement outerLayers, string digest, string media)
    {
        foreach (var layer in outerLayers.EnumerateArray())
        {
            if (layer.ValueKind != JsonValueKind.Object) continue;
            if (!layer.TryGetProperty("digest", out var digestEl) || digestEl.ValueKind != JsonValueKind.String) continue;
            if (!layer.TryGetProperty("mediaType", out var mediaEl) || mediaEl.ValueKind != JsonValueKind.String) continue;
            if (!string.Equals(mediaEl.GetString(), media, StringComparison.Ordinal)) continue;
            if (string.Equals(digestEl.GetString(), digest, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool TryReadSimpleText(string path, out string? text)
    {
        text = null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length <= 0 || fs.Length > 32L * 1024 * 1024) return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        text = ReadLayer(path);
        return !string.IsNullOrEmpty(text);
    }

    private static string? FromOf(JsonElement layer)
    {
        if (layer.TryGetProperty("from", out var fromEl) && fromEl.ValueKind == JsonValueKind.String) return fromEl.GetString();
        return null;
    }

    private static long? SizeOf(JsonElement layer)
    {
        if (layer.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var size)) return size;
        return null;
    }

    private static string DigestLabel(JsonElement layer)
    {
        if (layer.ValueKind != JsonValueKind.Object) return "no digest";
        if (!layer.TryGetProperty("digest", out var digest) || digest.ValueKind != JsonValueKind.String) return "no digest";
        var clean = TextSanitizer.Clean(digest.GetString());
        if (clean.Length == 0) return "no digest";
        if (clean.Length > 80) clean = clean[..80];
        return clean;
    }

    private static string LayerNote(int position, string label, string reason) =>
        "Layer " + position.ToString(CultureInfo.InvariantCulture) + " (" + label + ") " + reason + ".";

    private static void RewriteCoverage(ModelReport health, IReadOnlyList<string> scanned, IReadOnlyList<string> unscanned)
    {
        var existing = health.Findings.FirstOrDefault(f => f.Code == "split-summary");
        if (existing is not null) health.Findings.Remove(existing);
        var names = string.Join(", ", health.Files.Select(PartNames.Label));
        string hashed = Fmt.HashedOf(health.BytesHashed, health.TotalBytes);
        int files = health.Files.Count;
        var sb = new StringBuilder();
        sb.Append("Coverage: ").Append(files.ToString(CultureInfo.InvariantCulture));
        sb.Append(files == 1 ? " file (" : " files (");
        sb.Append(names).Append("). Hashed ").Append(hashed).Append('.');
        if (scanned.Count > 0)
        {
            sb.Append(" Additional ");
            sb.Append(scanned.Count == 1 ? "layer scanned: " : "layers scanned: ");
            AppendSentences(sb, scanned);
        }
        if (unscanned.Count > 0)
        {
            sb.Append(' ');
            sb.Append(unscanned.Count.ToString(CultureInfo.InvariantCulture));
            sb.Append(unscanned.Count == 1 ? " additional layer was not scanned: " : " additional layers were not scanned: ");
            AppendSentences(sb, unscanned);
        }
        health.Info["part_files"] = names;
        health.Info["hashed"] = hashed;
        health.Info["parts"] = files.ToString(CultureInfo.InvariantCulture);
        health.Add(Severity.Info, "split-summary", sb.ToString());
    }

    /// <summary>Joins notes that already end with a period, without adding a second one.</summary>
    private static void AppendSentences(StringBuilder sb, IReadOnlyList<string> parts)
    {
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0) sb.Append("; ");
            sb.Append(parts[i].TrimEnd());
        }
        if (sb.Length == 0 || sb[sb.Length - 1] != '.') sb.Append('.');
    }
}
