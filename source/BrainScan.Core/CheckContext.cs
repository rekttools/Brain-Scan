using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrainScan.Core;

internal static class MetaNumbers
{
    public static long? AsLong(object? v) => v switch
    {
        byte b => b, sbyte sb => sb, ushort us => us, short s => s,
        uint ui => ui, int i => i, ulong ul when ul <= long.MaxValue => (long)ul, long l => l,
        float f when float.IsFinite(f) => (long)f, double d when double.IsFinite(d) => (long)d,
        _ => null,
    };

    public static double? AsDouble(object? v) => v switch
    {
        byte b => b, sbyte sb => sb, ushort us => us, short s => s,
        uint ui => ui, int i => i, ulong ul => ul, long l => l,
        float f when float.IsFinite(f) => f, double d when double.IsFinite(d) => d,
        _ => null,
    };

    public static long? Elements(ulong[] dims)
    {
        long n = 1;
        foreach (var d in dims)
        {
            if (d > (ulong)long.MaxValue) return null;
            if (d != 0 && n > long.MaxValue / (long)d) return null;
            n *= (long)d;
        }
        return n;
    }
}

internal static class OnlineReference
{
    public static string Failed(string? why)
    {
        var detail = string.IsNullOrWhiteSpace(why) ? "the server did not return the file" : why.Trim();
        while (detail.EndsWith('.')) detail = detail[..^1];
        return "The online reference could not be fetched: " + detail + ".";
    }
}

internal static class HexHash
{
    public static string Sha256(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}

internal static class HubPaths
{
    public static string EscapeRepo(string repo) =>
        string.Join("/", repo.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Uri.EscapeDataString));

    public static string ResolveFile(string hub, string repo, string file) =>
        hub.TrimEnd('/') + "/" + EscapeRepo(repo) + "/resolve/main/" + file;

    public static string ModelApi(string hub, string repo) =>
        hub.TrimEnd('/') + "/api/models/" + EscapeRepo(repo);

    public static string ModelTree(string hub, string repo) =>
        ModelApi(hub, repo) + "/tree/main?recursive=true";
}

/// <summary>What was opened: the GGUF headers, merged metadata, and any Ollama layers.</summary>
internal sealed class ModelData
{
    public required ModelReport Health { get; init; }
    public required List<GgufFile> Headers { get; init; }
    public required Dictionary<string, object?> Meta { get; init; }
    public IReadOnlyList<string>? Tokens { get; init; }
    public string? TokensSha256 { get; init; }
    public string? TokensNote { get; init; }
    public string? OllamaApiName { get; init; }
    public string? OllamaTemplate { get; init; }
    public string? OllamaSystem { get; init; }
    public IReadOnlyList<string> OllamaTemplates { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> OllamaSystems { get; init; } = Array.Empty<string>();
    public IReadOnlyList<(string Source, string Text)> ExtraTexts { get; init; } = Array.Empty<(string, string)>();
    public string? OllamaProjector { get; init; }
    public string? OllamaSourceRepo { get; init; }
    public string DisplayName => Health.DisplayName;
    public bool HeaderOk => Headers.Count > 0;

    public string? Arch => Str("general.architecture");

    public long? Long(params string[] keys)
    {
        foreach (var k in keys)
            if (Meta.TryGetValue(k, out var v) && MetaNumbers.AsLong(v) is long n) return n;
        return null;
    }

    public double? Double(params string[] keys)
    {
        foreach (var k in keys)
            if (Meta.TryGetValue(k, out var v) && MetaNumbers.AsDouble(v) is double n) return n;
        return null;
    }

    public string? Str(params string[] keys)
    {
        foreach (var k in keys)
            if (Meta.TryGetValue(k, out var v) && v is string s && s.Length > 0) return s;
        return null;
    }

    public bool? Bool(params string[] keys)
    {
        foreach (var k in keys)
        {
            if (!Meta.TryGetValue(k, out var v) || v is null) continue;
            if (v is bool b) return b;
            if (MetaNumbers.AsLong(v) is long n) return n != 0;
        }
        return null;
    }
}

internal sealed class CheckContext : IDisposable
{
    public required ModelData Model { get; init; }
    public required CheckOptions Options { get; init; }
    public IProgress<string>? Progress { get; init; }
    public CancellationToken Cancel { get; init; }
    public IHubClient? Hub { get; init; }
    public IOllamaClient? Ollama { get; init; }
    public IProcessRunner? Process { get; init; }
    public string? BaseRepo { get; init; }
    public bool BaseIsGuess { get; init; }
    public string? BaseNote { get; init; }
    public List<TemplateText> Templates { get; } = new();
    /// <summary>Ollama model name resolved for this run only (an installed model matched by digest, or a temporary model). Never stored in the caller's options.</summary>
    public string? ResolvedOllamaModel { get; set; }

    /// <summary>Names a model file for output: for an Ollama blob the model:tag names plus the file name, otherwise the file name.</summary>
    public string Label(string path)
    {
        var index = Options.Scan.NameIndex ??= new OllamaNameIndex();
        return OllamaNameIndex.FullLabel(path, index.Lookup(path));
    }

    public JsonDocument? ConfigDoc { get; private set; }
    public string? ConfigError { get; private set; }
    private bool _configTried;
    public JsonDocument? TokenizerDoc { get; private set; }
    public JsonDocument? GenerationDoc { get; private set; }
    public string? TokenizerError { get; private set; }
    /// <summary>Set when tokenizer_config.json itself could not be fetched, even if generation_config.json was.</summary>
    public string? TokenizerConfigError { get; private set; }
    private bool _tokenizerTried;
    public bool? ModelWasLoaded { get; set; }
    private readonly List<JsonDocument> _docs = new();

    public void Track(JsonDocument doc) => _docs.Add(doc);

    public void Dispose()
    {
        foreach (var d in _docs) d.Dispose();
    }

    public void EnsureConfig()
    {
        if (_configTried) return;
        _configTried = true;
        if (!Options.Online || string.IsNullOrWhiteSpace(BaseRepo) || Hub is null) return;
        Cancel.ThrowIfCancellationRequested();
        var got = Hub.Get(HubPaths.ResolveFile(Options.HubUrl, BaseRepo, "config.json"), Cancel);
        if (!got.Ok || string.IsNullOrWhiteSpace(got.Body))
        {
            ConfigError = string.IsNullOrWhiteSpace(got.Error) ? "Couldn't read the original maker's config.json." : got.Error;
            return;
        }
        try { ConfigDoc = JsonDocument.Parse(got.Body); Track(ConfigDoc); }
        catch (JsonException) { ConfigError = "The original maker's config.json was not valid JSON."; }
    }

    public void EnsureTokenizerFiles()
    {
        if (_tokenizerTried) return;
        _tokenizerTried = true;
        if (!Options.Online || string.IsNullOrWhiteSpace(BaseRepo) || Hub is null) return;
        TokenizerDoc = FetchJson("tokenizer_config.json", out var err1);
        TokenizerConfigError = err1;
        GenerationDoc = FetchJson("generation_config.json", out var err2);
        if (TokenizerDoc is null && GenerationDoc is null)
            TokenizerError = err1 ?? err2 ?? "Couldn't read the original maker's tokenizer files.";
    }

    private JsonDocument? FetchJson(string file, out string? error)
    {
        error = null;
        Cancel.ThrowIfCancellationRequested();
        var got = Hub!.Get(HubPaths.ResolveFile(Options.HubUrl, BaseRepo!, file), Cancel);
        if (!got.Ok || string.IsNullOrWhiteSpace(got.Body))
        {
            error = got.Error ?? ("Couldn't read " + file + ".");
            return null;
        }
        try
        {
            var doc = JsonDocument.Parse(got.Body);
            Track(doc);
            return doc;
        }
        catch (JsonException)
        {
            error = file + " was not valid JSON.";
            return null;
        }
    }

    public string? OllamaModelName()
    {
        if (!string.IsNullOrWhiteSpace(Model.OllamaApiName)) return Model.OllamaApiName;
        if (!string.IsNullOrWhiteSpace(ResolvedOllamaModel)) return ResolvedOllamaModel.Trim();
        if (!string.IsNullOrWhiteSpace(Options.OllamaModel)) return Options.OllamaModel.Trim();
        if (!string.IsNullOrWhiteSpace(Options.OllamaName)) return Options.OllamaName.Trim();
        return null;
    }
}

internal sealed class Accum
{
    public CheckResult Result { get; }
    private CheckStatus _status = CheckStatus.Good;
    private bool _set;

    public Accum(int number, string id, string title)
    {
        Result = new CheckResult { Number = number, Id = id, Title = title, Status = CheckStatus.Good };
    }

    public void Good(string reason)
    {
        if (!_set || _status == CheckStatus.NotChecked)
        {
            _status = CheckStatus.Good;
            Result.Status = CheckStatus.Good;
            Result.Reason = reason;
            Result.WhatToDo = "";
            _set = true;
        }
    }

    public void SetGoodReason(string reason)
    {
        if (!_set || Result.Status == CheckStatus.Good)
        {
            _status = CheckStatus.Good;
            Result.Status = CheckStatus.Good;
            Result.Reason = reason;
            Result.WhatToDo = "";
            _set = true;
        }
    }

    public void Raise(CheckStatus status, string reason, string? whatToDo = null)
    {
        if (status == CheckStatus.NotChecked)
        {
            if (!_set)
            {
                _status = CheckStatus.NotChecked;
                Result.Status = CheckStatus.NotChecked;
                Result.Reason = reason;
                Result.WhatToDo = "";
                _set = true;
            }
            else Detail(reason);
            return;
        }
        int rank = ModelCheckReport.Rank(status);
        int cur = _set ? ModelCheckReport.Rank(_status) : -1;
        if (!_set || rank > cur)
        {
            // A Good summary such as "looks ordinary" is no longer true once the check is raised.
            if (_set && _status != CheckStatus.Good && !string.IsNullOrWhiteSpace(Result.Reason))
                Result.Details.Insert(0, Result.Reason);
            _status = status;
            Result.Status = status;
            Result.Reason = reason;
            Result.WhatToDo = status is CheckStatus.Warning or CheckStatus.Bad ? (whatToDo ?? "") : "";
            _set = true;
        }
        else Detail(reason);
    }

    /// <summary>Sets the check to Good even after a Warning, keeping the old reason as a detail. Never used to hide Bad.</summary>
    public void ForceGood(string reason)
    {
        if (_set && _status == CheckStatus.Bad) return;
        if (_set && _status == CheckStatus.Warning && !string.IsNullOrWhiteSpace(Result.Reason))
            Result.Details.Insert(0, Result.Reason);
        _status = CheckStatus.Good;
        Result.Status = CheckStatus.Good;
        Result.Reason = reason;
        Result.WhatToDo = "";
        _set = true;
    }

    public void Detail(string line)
    {
        if (!string.IsNullOrWhiteSpace(line)) Result.Details.Add(line);
    }

    public void Data(string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) Result.Data[key] = value;
    }
}

internal static class JsonPick
{
    public static bool TryNum(JsonElement root, string path, out double value)
    {
        if (TryElement(root, path, out var el) && TryAsDouble(el, out value)) return true;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("text_config", out var text)
            && text.ValueKind == JsonValueKind.Object && TryElement(text, path, out el) && TryAsDouble(el, out value))
            return true;
        // Prefer text_config when the caller asks us to look there first by trying it above only as fallback.
        // A second pass below prefers text_config when the root also has the key: callers that want
        // text_config first use TryNumPreferText.
        value = 0;
        return false;
    }

    public static bool TryNumPreferText(JsonElement root, IEnumerable<string> paths, out double value, out string? used)
    {
        used = null;
        value = 0;
        JsonElement text = default;
        bool hasText = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("text_config", out text) && text.ValueKind == JsonValueKind.Object;
        foreach (var path in paths)
        {
            if (hasText && TryElement(text, path, out var el) && TryAsDouble(el, out value)) { used = path; return true; }
            if (TryElement(root, path, out el) && TryAsDouble(el, out value)) { used = path; return true; }
        }
        return false;
    }

    public static bool TryStringPreferText(JsonElement root, IEnumerable<string> paths, out string value)
    {
        value = "";
        JsonElement text = default;
        bool hasText = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("text_config", out text) && text.ValueKind == JsonValueKind.Object;
        foreach (var path in paths)
        {
            if (hasText && TryElement(text, path, out var el) && el.ValueKind == JsonValueKind.String && el.GetString() is string s1)
            { value = s1; return true; }
            if (TryElement(root, path, out el) && el.ValueKind == JsonValueKind.String && el.GetString() is string s2)
            { value = s2; return true; }
        }
        return false;
    }

    public static bool TryElement(JsonElement root, string path, out JsonElement el)
    {
        el = root;
        if (root.ValueKind != JsonValueKind.Object) return false;
        foreach (var part in path.Split('.'))
        {
            if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(part, out el)) return false;
        }
        return true;
    }

    public static bool TryAsDouble(JsonElement el, out double value)
    {
        value = 0;
        if (el.ValueKind == JsonValueKind.Number) return el.TryGetDouble(out value) && double.IsFinite(value);
        return false;
    }

    public static List<long> IntList(JsonElement el)
    {
        var list = new List<long>();
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var n)) list.Add(n);
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt64(out var v)) list.Add(v);
        }
        return list;
    }

    public static string? TokenText(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.String) return el.GetString();
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String)
            return c.GetString();
        return null;
    }

    public static bool Close(double a, double b)
    {
        double denom = Math.Max(Math.Abs(a), Math.Abs(b));
        if (denom == 0) return true;
        return Math.Abs(a - b) / denom <= 1e-6;
    }

    public static string Num(double v) =>
        Math.Abs(v - Math.Round(v)) < 1e-9 ? Math.Round(v).ToString("0", CultureInfo.InvariantCulture) : v.ToString("G7", CultureInfo.InvariantCulture);
}

internal static class BaseRepo
{
    private static readonly Regex Id = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,80}$", RegexOptions.CultureInvariant);

    public static (string? Repo, bool Guess, string? Note) Resolve(ModelData model, CheckOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.Base))
        {
            var given = options.Base.Trim().Trim('/');
            return IdOk(given) ? (given, false, null) : (null, false, "The --base value is not an ORG/NAME id.");
        }
        var url = model.Str("general.base_model.0.repo_url");
        var fromUrl = FromUrl(url);
        if (fromUrl is not null) return (fromUrl, false, null);
        var org = model.Str("general.base_model.0.organization");
        var name = model.Str("general.base_model.0.name");
        if (org is not null && name is not null && IdOk(org + "/" + name))
            return (org + "/" + name, true, "Base repo was guessed from general.base_model organization and name.");
        return (null, false, null);
    }

    public static bool IdOk(string repo)
    {
        var parts = repo.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 2
            && Id.IsMatch(parts[0]) && Id.IsMatch(parts[1])
            && !parts[0].Contains("..", StringComparison.Ordinal)
            && !parts[1].Contains("..", StringComparison.Ordinal);
    }

    public static string? FromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var s = url.Trim();
        var idx = s.IndexOf("huggingface.co/", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        s = s[(idx + "huggingface.co/".Length)..];
        var cut = s.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0) s = s[..cut];
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        s = s.Trim('/');
        var parts = s.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        // Drop tree/blob/resolve tails and validate against the strict ORG/NAME allowlist.
        var candidate = parts[0] + "/" + parts[1];
        return IdOk(candidate) ? candidate : null;
    }
}
