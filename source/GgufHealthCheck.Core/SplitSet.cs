using System.Text.RegularExpressions;

namespace GgufHealthCheck.Core;

/// <summary>Finds the shards of a split model ("name-00001-of-00003.gguf").</summary>
public static class SplitSet
{
    private static readonly Regex Pattern = new(@"^(?<stem>.+)-(?<no>\d{5})-of-(?<count>\d{5})(?<ext>\.gguf)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public sealed record SplitName(string Stem, int Number, int Count, string Extension);

    public static SplitName? Parse(string fileName)
    {
        var m = Pattern.Match(fileName);
        if (!m.Success) return null;
        int no = int.Parse(m.Groups["no"].Value), count = int.Parse(m.Groups["count"].Value);
        if (no < 1 || count < 1 || no > count) return null;
        return new SplitName(m.Groups["stem"].Value, no, count, m.Groups["ext"].Value);
    }

    /// <summary>Expected full paths of every shard in the set (they may not all exist).</summary>
    public static IReadOnlyList<string> ExpectedShards(string path)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full) ?? ".";
        var sn = Parse(Path.GetFileName(full));
        if (sn is null) return new[] { full };
        var list = new List<string>(sn.Count);
        for (int i = 1; i <= sn.Count; i++)
            list.Add(Path.Combine(dir, $"{sn.Stem}-{i:D5}-of-{sn.Count:D5}{sn.Extension}"));
        return list;
    }

    /// <summary>A key that is the same for every shard of one set (case-sensitive, like the file system may be).</summary>
    public static string GroupKey(string path)
    {
        var full = Path.GetFullPath(path);
        var sn = Parse(Path.GetFileName(full));
        return sn is null ? full : Path.Combine(Path.GetDirectoryName(full) ?? ".", $"{sn.Stem}-of-{sn.Count:D5}{sn.Extension}");
    }
}
