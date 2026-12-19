using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BrainScan.Core;

/// <summary>
/// Local hash ledger. Writes are a temp file in the same folder, then a replace.
/// The file never stores full local paths: each entry keeps a one-way path id ("id:" + SHA-256 of the
/// normalized full path) so the same file is still recognised on the next check, plus the file name.
/// </summary>
internal static class LedgerStore
{
    internal sealed class Entry
    {
        public string Path { get; set; } = "";
        public string FileName { get; set; } = "";
        /// <summary>For an Ollama blob: the model:tag names that used it the last time it was checked.</summary>
        public List<string> ModelNames { get; set; } = new();
        public long Size { get; set; }
        public string LastWriteUtc { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public string FirstSeenUtc { get; set; } = "";
        public string LastCheckedUtc { get; set; } = "";
    }

    public static string DefaultPath()
    {
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrainScan", "ledger.json");
        if (OperatingSystem.IsMacOS())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "BrainScan", "ledger.json");
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var root = string.IsNullOrWhiteSpace(xdg)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share")
            : xdg;
        return Path.Combine(root, "BrainScan", "ledger.json");
    }

    public const long MaxLedgerBytes = 16 * 1024 * 1024;

    public static List<Entry> Load(string path, out string? error, long maxBytes = MaxLedgerBytes)
    {
        error = null;
        if (!File.Exists(path)) return new List<Entry>();
        try
        {
            var fi = new FileInfo(path);
            if (fi.Length > maxBytes)
            {
                error = "The ledger file is too large to read.";
                return new List<Entry>();
            }
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var list = new List<Entry>();
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("version", out var ver) || !ver.TryGetInt32(out var vn) || vn != 1
                || !doc.RootElement.TryGetProperty("entries", out var arr) || arr.ValueKind != JsonValueKind.Array)
            {
                error = "The ledger file could not be read.";
                return list;
            }
            foreach (var e in arr.EnumerateArray())
            {
                list.Add(new Entry
                {
                    Path = Str(e, "path"),
                    FileName = Str(e, "file_name"),
                    ModelNames = e.TryGetProperty("model_names", out var mn) && mn.ValueKind == JsonValueKind.Array
                        ? mn.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").ToList()
                        : new List<string>(),
                    Size = e.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var n) ? n : 0,
                    LastWriteUtc = Str(e, "last_write_utc"),
                    Sha256 = Str(e, "sha256"),
                    FirstSeenUtc = Str(e, "first_seen_utc"),
                    LastCheckedUtc = Str(e, "last_checked_utc"),
                });
            }
            return list;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            error = "The ledger file could not be read.";
            return new List<Entry>();
        }
    }

    public static void Save(string path, List<Entry> entries)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("version", 1);
            w.WriteStartArray("entries");
            foreach (var e in entries)
            {
                w.WriteStartObject();
                w.WriteString("path", StoredPathId(e.Path));
                w.WriteString("file_name", e.FileName);
                if (e.ModelNames.Count > 0)
                {
                    w.WriteStartArray("model_names");
                    foreach (var name in e.ModelNames) w.WriteStringValue(name);
                    w.WriteEndArray();
                }
                w.WriteNumber("size", e.Size);
                w.WriteString("last_write_utc", e.LastWriteUtc);
                w.WriteString("sha256", e.Sha256);
                w.WriteString("first_seen_utc", e.FirstSeenUtc);
                w.WriteString("last_checked_utc", e.LastCheckedUtc);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        if (File.Exists(path)) File.Replace(tmp, path, destinationBackupFileName: null);
        else File.Move(tmp, path);
    }

    private const string PathIdPrefix = "id:";

    /// <summary>True when two ledger paths (stored ids, older full paths, or real paths) name the same file.</summary>
    public static bool SamePath(string a, string b) => string.Equals(StoredPathId(a), StoredPathId(b), StringComparison.Ordinal);

    /// <summary>
    /// The value written to the ledger: "id:" plus the SHA-256 of the normalized full path.
    /// A stored id is returned unchanged. Older ledgers that stored full paths still match,
    /// and are rewritten with ids the next time the ledger is saved.
    /// </summary>
    internal static string StoredPathId(string path)
    {
        if (IsPathId(path)) return path.ToLowerInvariant();
        string full;
        try { full = Path.GetFullPath(path); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { full = path; }
        full = Path.TrimEndingDirectorySeparator(full);
        if (OperatingSystem.IsWindows()) full = full.ToUpperInvariant();
        return PathIdPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full))).ToLowerInvariant();
    }

    private static bool IsPathId(string s) =>
        s.Length == PathIdPrefix.Length + 64 && s.StartsWith(PathIdPrefix, StringComparison.Ordinal)
        && s.AsSpan(PathIdPrefix.Length).ToString().All(Uri.IsHexDigit);

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
