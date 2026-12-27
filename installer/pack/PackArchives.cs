using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args.Length == 2 && args[0] == "pack")
{
    Pack(args[1]);
    return 0;
}
if (args.Length == 3 && args[0] == "verify")
{
    Verify(args[1], args[2]);
    return 0;
}
Console.Error.WriteLine("usage: PackArchives pack manifest.json | verify zip tar.gz");
return 2;

static void Pack(string manifestPath)
{
    var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath), JsonOptions())
        ?? throw new InvalidDataException("Empty manifest.");
    if (manifest.Files.Count == 0) throw new InvalidDataException("Manifest has no files.");
    var prefix = manifest.Prefix.Replace('\\', '/').Trim('/');
    var seen = new HashSet<string>(StringComparer.Ordinal);
    var rows = new List<(string Rel, string Src, string Hash)>();
    foreach (var file in manifest.Files)
    {
        var rel = file.Rel.Replace('\\', '/').TrimStart('/');
        if (rel.Length == 0 || rel.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) || rel.Contains("..", StringComparison.Ordinal))
            throw new InvalidDataException("Refusing archive path " + rel);
        if (!seen.Add(rel)) throw new InvalidDataException("Duplicate archive path " + rel);
        if (!File.Exists(file.Src)) throw new FileNotFoundException("Missing pack input.", file.Src);
        rows.Add((rel, file.Src, HashFile(file.Src)));
    }
    rows.Sort((a, b) => string.CompareOrdinal(a.Rel, b.Rel));
    var sums = new StringBuilder();
    foreach (var row in rows)
        sums.Append(row.Hash).Append("  ").Append(row.Rel).Append('\n');
    var sumBytes = Encoding.ASCII.GetBytes(sums.ToString());
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(manifest.Out))!);
    if (manifest.Kind.Equals("zip", StringComparison.OrdinalIgnoreCase))
        WriteZip(manifest.Out, prefix, rows, sumBytes);
    else if (manifest.Kind.Equals("tar", StringComparison.OrdinalIgnoreCase))
        WriteTar(manifest.Out, prefix, manifest.Exec, rows, sumBytes);
    else
        throw new InvalidDataException("kind must be zip or tar.");
    Console.WriteLine("packed " + manifest.Out);
}

static void WriteZip(string outPath, string prefix, List<(string Rel, string Src, string Hash)> rows, byte[] sums)
{
    using var fs = new FileStream(outPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
    using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
    foreach (var row in rows)
    {
        var entry = zip.CreateEntry(prefix + "/" + row.Rel, CompressionLevel.Optimal);
        using var target = entry.Open();
        using var source = File.OpenRead(row.Src);
        source.CopyTo(target);
    }
    var sumsEntry = zip.CreateEntry(prefix + "/SHA256SUMS.txt", CompressionLevel.Optimal);
    using var sumsStream = sumsEntry.Open();
    sumsStream.Write(sums, 0, sums.Length);
}

static void WriteTar(string outPath, string prefix, string exec, List<(string Rel, string Src, string Hash)> rows, byte[] sums)
{
    using var fs = File.Create(outPath);
    using var gz = new GZipStream(fs, CompressionLevel.Optimal, leaveOpen: true);
    using var tar = new System.Formats.Tar.TarWriter(gz, System.Formats.Tar.TarEntryFormat.Pax, leaveOpen: true);
    foreach (var row in rows)
    {
        using var source = File.OpenRead(row.Src);
        var entry = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, prefix + "/" + row.Rel)
        {
            Mode = row.Rel == exec ? ExecMode() : DataMode(),
            DataStream = source,
        };
        tar.WriteEntry(entry);
    }
    using var sumStream = new MemoryStream(sums, writable: false);
    var sumEntry = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, prefix + "/SHA256SUMS.txt")
    {
        Mode = DataMode(),
        DataStream = sumStream,
    };
    tar.WriteEntry(sumEntry);
}

static void Verify(string zipPath, string tarPath)
{
    VerifyZip(zipPath);
    VerifyTar(tarPath);
    Console.WriteLine("verified " + zipPath);
    Console.WriteLine("verified " + tarPath);
}

static void VerifyZip(string path)
{
    using var zip = ZipFile.OpenRead(path);
    if (zip.Entries.Any(e => e.FullName.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) || e.FullName.EndsWith(".wixpdb", StringComparison.OrdinalIgnoreCase)))
        throw new InvalidDataException("zip contains a pdb");
    var sums = zip.Entries.Single(e => e.FullName.Replace('\\', '/').EndsWith("/SHA256SUMS.txt", StringComparison.Ordinal));
    using var reader = new StreamReader(sums.Open(), Encoding.ASCII);
    var listed = ParseSums(reader.ReadToEnd());
    var prefix = sums.FullName.Replace('\\', '/');
    prefix = prefix[..prefix.LastIndexOf('/')];
    foreach (var (rel, hash) in listed)
    {
        var entry = zip.Entries.SingleOrDefault(e => e.FullName.Replace('\\', '/') == prefix + "/" + rel)
            ?? throw new InvalidDataException("zip sums name a missing file " + rel);
        using var stream = entry.Open();
        var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        if (actual != hash) throw new InvalidDataException("zip hash mismatch for " + rel);
    }
    foreach (var entry in zip.Entries)
    {
        var name = entry.FullName.Replace('\\', '/');
        if (name.EndsWith('/')) continue;
        var rel = name[(prefix.Length + 1)..];
        if (rel == "SHA256SUMS.txt") continue;
        if (!listed.ContainsKey(rel)) throw new InvalidDataException("zip file missing from SHA256SUMS: " + rel);
    }
}

static void VerifyTar(string path)
{
    using var fs = File.OpenRead(path);
    using var gz = new GZipStream(fs, CompressionMode.Decompress);
    using var tar = new System.Formats.Tar.TarReader(gz);
    var files = new List<(string Name, int Mode, byte[] Data)>();
    while (tar.GetNextEntry() is { } entry)
    {
        if (entry.EntryType != System.Formats.Tar.TarEntryType.RegularFile) continue;
        var name = entry.Name.Replace('\\', '/');
        if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".wixpdb", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("tar contains a pdb");
        using var ms = new MemoryStream();
        entry.DataStream?.CopyTo(ms);
        files.Add((name, ((int)entry.Mode) & 0xFFF, ms.ToArray()));
    }
    var sums = files.Single(f => f.Name.EndsWith("/SHA256SUMS.txt", StringComparison.Ordinal));
    var prefix = sums.Name[..sums.Name.LastIndexOf('/')];
    var listed = ParseSums(Encoding.ASCII.GetString(sums.Data));
    foreach (var file in files)
    {
        var rel = file.Name[(prefix.Length + 1)..];
        int expect = rel == "brainscan" ? 0x1ED : 0x1A4;
        if (file.Mode != expect) throw new InvalidDataException(rel + " mode is " + Convert.ToString(file.Mode, 8) + ", expected " + Convert.ToString(expect, 8));
        if (rel == "SHA256SUMS.txt") continue;
        if (!listed.TryGetValue(rel, out var hash)) throw new InvalidDataException("tar file missing from SHA256SUMS: " + rel);
        var actual = Convert.ToHexString(SHA256.HashData(file.Data)).ToLowerInvariant();
        if (actual != hash) throw new InvalidDataException("tar hash mismatch for " + rel);
    }
    foreach (var rel in listed.Keys)
        if (!files.Any(f => f.Name == prefix + "/" + rel)) throw new InvalidDataException("tar sums name a missing file " + rel);
}

static Dictionary<string, string> ParseSums(string text)
{
    var map = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
    {
        if (raw.Length == 0) continue;
        int gap = raw.IndexOf("  ", StringComparison.Ordinal);
        if (gap < 0) throw new InvalidDataException("bad sums line: " + raw);
        map[raw[(gap + 2)..]] = raw[..gap];
    }
    return map;
}

static string HashFile(string path)
{
    using var stream = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
}

static JsonSerializerOptions JsonOptions() => new() { PropertyNameCaseInsensitive = true };

static UnixFileMode ExecMode() =>
    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
    UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

static UnixFileMode DataMode() =>
    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

sealed class Manifest
{
    public string Out { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Prefix { get; set; } = "";
    public string Exec { get; set; } = "";
    public List<PackFile> Files { get; set; } = new();
}

sealed class PackFile
{
    public string Rel { get; set; } = "";
    public string Src { get; set; } = "";
}
