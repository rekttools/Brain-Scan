namespace BrainScan.Core;

/// <summary>
/// Finds an Ollama models directory from systemd unit files. Missing and unreadable files are ignored.
/// Drop-ins override the base unit, and a later assignment overrides an earlier one.
/// </summary>
internal static class SystemdModels
{
    internal const int MaxFileBytes = 256 * 1024;

    internal static IReadOnlyList<string> Discover(
        string? overrideDirectory,
        string? environmentVariable,
        string? homeDirectory,
        Func<string, string?> readText,
        Func<string, IReadOnlyList<string>> listDropIns,
        bool includeLinuxDefaults,
        bool probeSystemd)
    {
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
            return new[] { overrideDirectory.Trim() };

        var list = new List<string>();
        Add(list, environmentVariable);
        if (probeSystemd)
            Add(list, EffectivePath(homeDirectory, readText, listDropIns));
        if (!string.IsNullOrWhiteSpace(homeDirectory))
            Add(list, Path.Combine(homeDirectory, ".ollama", "models"));
        if (includeLinuxDefaults)
        {
            Add(list, "/usr/share/ollama/.ollama/models");
            Add(list, "/var/lib/ollama/.ollama/models");
            Add(list, "/var/lib/ollama/models");
        }
        return list;
    }

    internal static string? ReadCapped(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxFileBytes) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<string> ListDropIns(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return Array.Empty<string>();
            return Directory.EnumerateFiles(directory, "*.conf").OrderBy(Path.GetFileName, StringComparer.Ordinal).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Applies one unit or drop-in. <paramref name="readText"/> reads EnvironmentFile targets.</summary>
    internal static string? ApplyText(string? current, string text, Func<string, string?>? readText)
    {
        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';' or '[') continue;
            if (line.StartsWith("Environment=", StringComparison.Ordinal))
                current = ApplyEnvironment(current, line["Environment=".Length..]);
            else if (line.StartsWith("EnvironmentFile=", StringComparison.Ordinal))
                current = ApplyEnvironmentFile(current, line["EnvironmentFile=".Length..], readText);
        }
        return current;
    }

    private static string? EffectivePath(string? home, Func<string, string?> readText, Func<string, IReadOnlyList<string>> listDropIns)
    {
        string? current = null;
        void Apply(string path)
        {
            string? text;
            try { text = readText(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { return; }
            if (string.IsNullOrEmpty(text)) return;
            current = ApplyText(current, text, readText);
        }

        Apply("/usr/lib/systemd/system/ollama.service");
        Apply("/lib/systemd/system/ollama.service");
        Apply("/etc/systemd/system/ollama.service");
        foreach (var conf in listDropIns("/etc/systemd/system/ollama.service.d").OrderBy(Path.GetFileName, StringComparer.Ordinal))
            Apply(conf);
        if (!string.IsNullOrWhiteSpace(home))
        {
            var root = home.TrimEnd('/', '\\');
            Apply(root + "/.config/systemd/user/ollama.service");
            foreach (var conf in listDropIns(root + "/.config/systemd/user/ollama.service.d").OrderBy(Path.GetFileName, StringComparer.Ordinal))
                Apply(conf);
        }
        return string.IsNullOrWhiteSpace(current) ? null : current;
    }

    private static string? ApplyEnvironment(string? current, string raw)
    {
        foreach (var token in Tokens(raw))
        {
            int eq = token.IndexOf('=');
            if (eq < 0)
            {
                if (token == "OLLAMA_MODELS") current = null;
                continue;
            }
            if (token[..eq] == "OLLAMA_MODELS") current = token[(eq + 1)..];
        }
        return current;
    }

    private static string? ApplyEnvironmentFile(string? current, string raw, Func<string, string?>? readText)
    {
        if (readText is null) return current;
        foreach (var token in Tokens(raw))
        {
            var path = token.StartsWith("-", StringComparison.Ordinal) ? token[1..] : token;
            if (!IsSafeEnvPath(path)) continue;
            string? text;
            try { text = readText(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { continue; }
            if (string.IsNullOrEmpty(text)) continue;
            if (TryReadEnvFile(text, out var value)) current = value;
        }
        return current;
    }

    private static bool TryReadEnvFile(string text, out string value)
    {
        value = "";
        bool found = false;
        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line.StartsWith("export ", StringComparison.Ordinal)) line = line["export ".Length..].TrimStart();
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            if (line[..eq].Trim() != "OLLAMA_MODELS") continue;
            var parsed = Tokens(line[(eq + 1)..]).FirstOrDefault() ?? UnquoteWhole(line[(eq + 1)..].Trim());
            value = parsed;
            found = true;
        }
        return found;
    }

    private static string UnquoteWhole(string text)
    {
        if (text.Length >= 2 && ((text[0] == '"' && text[^1] == '"') || (text[0] == '\'' && text[^1] == '\'')))
            return text[1..^1];
        return text;
    }

    internal static bool IsSafeEnvPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0) return false;
        bool unix = path[0] is '/' or '\\';
        bool windows = path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';
        if (!unix && !windows) return false;
        foreach (var part in path.Split('/', '\\'))
            if (part is ".." or ".") return false;
        return true;
    }

    private static List<string> Tokens(string raw)
    {
        var list = new List<string>();
        int i = 0;
        while (i < raw.Length)
        {
            while (i < raw.Length && char.IsWhiteSpace(raw[i])) i++;
            if (i >= raw.Length) break;
            var sb = new System.Text.StringBuilder();
            char quote = '\0';
            while (i < raw.Length)
            {
                char c = raw[i];
                if (quote != '\0')
                {
                    if (c == '\\' && i + 1 < raw.Length) { sb.Append(raw[i + 1]); i += 2; continue; }
                    if (c == quote) { quote = '\0'; i++; continue; }
                    sb.Append(c);
                    i++;
                    continue;
                }
                if (c is '"' or '\'') { quote = c; i++; continue; }
                if (char.IsWhiteSpace(c)) break;
                sb.Append(c);
                i++;
            }
            if (sb.Length > 0) list.Add(sb.ToString());
        }
        return list;
    }

    private static void Add(List<string> list, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var trimmed = path.Trim();
        if (trimmed.Length > 1)
            trimmed = trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 0) return;
        if (list.Any(existing => string.Equals(existing, trimmed, StringComparison.Ordinal))) return;
        list.Add(trimmed);
    }
}
