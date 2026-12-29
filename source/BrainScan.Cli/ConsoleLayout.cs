using System.Globalization;
using System.Text;

namespace BrainScan.Cli;

/// <summary>
/// Word wrap for interactive result text. Redirected writers are left unchanged.
/// ANSI color sequences take no columns, and a color stays with the text it paints.
/// </summary>
internal static class ConsoleLayout
{
    internal static string ForWriter(TextWriter writer, string text)
    {
        if (!ReferenceEquals(writer, Console.Out)) return text;
        int width = UsableWidth();
        return width <= 0 ? text : Wrap(text, width);
    }

    internal static string Wrap(string text, int width)
    {
        if (width <= 0 || string.IsNullOrEmpty(text)) return text;
        bool crlf = text.Contains("\r\n", StringComparison.Ordinal);
        string sep = crlf ? "\r\n" : "\n";
        string body = text.Replace("\r\n", "\n").Replace("\r", "\n");
        var parts = body.Split('\n');
        var sb = new StringBuilder(text.Length + 32);
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0) sb.Append(sep);
            if (parts[i].Length == 0) continue;
            var lines = new List<string>();
            WrapLogicalLine(parts[i], width, lines);
            for (int j = 0; j < lines.Count; j++)
            {
                if (j > 0) sb.Append(sep);
                sb.Append(lines[j]);
            }
        }
        return sb.ToString();
    }

    internal static int VisibleWidth(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int width = 0;
        for (int i = 0; i < text.Length;)
        {
            if (TryReadAnsi(text, i, out int n)) { i += n; continue; }
            width++;
            i++;
        }
        return width;
    }

    /// <summary>Column where the row's own text starts, so a continuation lines up with it.</summary>
    internal static int TextColumn(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] == ' ') i++;
        int start = i;
        if (i < line.Length && line[i] == '[')
        {
            int close = line.IndexOf(']', i);
            if (close > i && close + 1 < line.Length && line[close + 1] == ' ')
            {
                i = close + 2;
                if (line.AsSpan(i).StartsWith("Coverage:"))
                    return ColumnAfterLabel(line, i + "Coverage:".Length);
                int gap = LastGapColumn(line, i);
                return gap >= 0 ? gap : i;
            }
        }
        if (line.AsSpan(i).StartsWith("Coverage:"))
            return ColumnAfterLabel(line, i + "Coverage:".Length);
        int plain = LastGapColumn(line, start);
        return plain >= 0 ? plain : start;
    }

    private static int UsableWidth()
    {
        try
        {
            if (Console.IsOutputRedirected) return 0;
            int width = Console.WindowWidth;
            if (width <= 2) return 0;
            return width - 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or PlatformNotSupportedException)
        {
            return 0;
        }
    }

    private static int ColumnAfterLabel(string line, int i)
    {
        while (i < line.Length && line[i] == ' ') i++;
        return i;
    }

    private static int LastGapColumn(string line, int from)
    {
        int last = -1;
        int i = from;
        while (i < line.Length)
        {
            if (line[i] != ' ') { i++; continue; }
            int j = i;
            while (j < line.Length && line[j] == ' ') j++;
            if (j - i >= 2 && j < line.Length) last = j;
            i = j;
        }
        return last;
    }

    private static void WrapLogicalLine(string line, int width, List<string> dest)
    {
        int cov = line.IndexOf("Coverage:", StringComparison.Ordinal);
        if (cov >= 0)
        {
            int hashed = line.IndexOf(". Hashed ", cov, StringComparison.Ordinal);
            if (hashed >= 0)
            {
                int col = TextColumn(line);
                WrapOne(line[..(hashed + 1)].TrimEnd(), width, dest);
                WrapOne(new string(' ', col) + line[(hashed + 2)..].TrimEnd(), width, dest);
                return;
            }
        }
        WrapOne(line, width, dest);
    }

    private static void WrapOne(string line, int width, List<string> dest)
    {
        int col = TextColumn(line);
        if (col > line.Length) col = line.Length;
        string prefix = line[..col];
        string content = line[col..];
        int prefixWidth = VisibleWidth(prefix);
        int room = width - prefixWidth;
        if (room < 1 || VisibleWidth(content) <= room)
        {
            dest.Add(line);
            return;
        }

        var rows = new List<string>();
        var current = new StringBuilder(prefix);
        int indentLen = prefix.Length;
        int used = 0;
        string? active = null;
        var pendingAnsi = new StringBuilder();
        int pendingSpaces = 0;

        void AppendPiece(string s, int visible)
        {
            current.Append(s);
            used += visible;
            NoteSgr(s);
        }

        void NoteSgr(string s)
        {
            for (int n = 0; n < s.Length;)
            {
                if (!TryReadAnsi(s, n, out int len)) { n++; continue; }
                if (IsSgr(s, n, len))
                    active = IsResetSgr(s, n, len) ? null : s.Substring(n, len);
                n += len;
            }
        }

        void Newline()
        {
            while (current.Length > indentLen && current[current.Length - 1] == ' ')
                current.Length--;
            if (active is not null) current.Append("\u001b[0m");
            rows.Add(current.ToString());
            current.Clear();
            current.Append(' ', prefixWidth);
            if (active is not null) current.Append(active);
            indentLen = current.Length;
            used = 0;
        }

        void Place(string word, int wordWidth)
        {
            string lead = pendingAnsi.ToString();
            pendingAnsi.Clear();
            if (wordWidth > room)
            {
                pendingSpaces = 0;
                if (used > 0) Newline();
                HardBreak(lead + word);
                return;
            }
            int spaces = used == 0 ? 0 : pendingSpaces;
            pendingSpaces = 0;
            if (used > 0 && used + spaces + wordWidth > room)
            {
                Newline();
                spaces = 0;
            }
            if (spaces > 0) AppendPiece(new string(' ', spaces), spaces);
            if (lead.Length > 0) AppendPiece(lead, 0);
            AppendPiece(word, wordWidth);
        }

        void HardBreak(string s)
        {
            var chunk = new StringBuilder();
            int chunkWidth = 0;
            for (int p = 0; p < s.Length;)
            {
                if (TryReadAnsi(s, p, out int n))
                {
                    chunk.Append(s, p, n);
                    p += n;
                    continue;
                }
                if (chunkWidth == room)
                {
                    AppendPiece(chunk.ToString(), chunkWidth);
                    Newline();
                    chunk.Clear();
                    chunkWidth = 0;
                }
                chunk.Append(s[p]);
                chunkWidth++;
                p++;
            }
            if (chunk.Length > 0)
            {
                AppendPiece(chunk.ToString(), chunkWidth);
                Newline();
            }
        }

        for (int i = 0; i < content.Length;)
        {
            if (TryReadAnsi(content, i, out int n))
            {
                pendingAnsi.Append(content, i, n);
                i += n;
                continue;
            }
            if (content[i] == ' ')
            {
                pendingSpaces++;
                i++;
                continue;
            }
            var word = new StringBuilder();
            int wordWidth = 0;
            while (i < content.Length && content[i] != ' ')
            {
                if (TryReadAnsi(content, i, out int an))
                {
                    word.Append(content, i, an);
                    i += an;
                    continue;
                }
                word.Append(content[i]);
                wordWidth++;
                i++;
            }
            Place(word.ToString(), wordWidth);
        }
        if (pendingAnsi.Length > 0) AppendPiece(pendingAnsi.ToString(), 0);
        while (current.Length > indentLen && current[current.Length - 1] == ' ')
            current.Length--;
        if (!(rows.Count > 0 && current.Length == indentLen))
            rows.Add(current.ToString());
        dest.AddRange(rows);
    }

    private static bool TryReadAnsi(string s, int i, out int len)
    {
        len = 0;
        if ((uint)i >= (uint)s.Length) return false;
        char c = s[i];
        if (c == '\u001b')
        {
            if (i + 1 >= s.Length) { len = 1; return true; }
            char next = s[i + 1];
            if (next == '[') return ReadUntilFinal(s, i + 2, i, out len);
            if (next == ']') return ReadOsc(s, i + 2, i, out len);
            len = 2;
            return true;
        }
        if (c == '\u009b') return ReadUntilFinal(s, i + 1, i, out len);
        return false;
    }

    private static bool ReadUntilFinal(string s, int p, int start, out int len)
    {
        while (p < s.Length)
        {
            char ch = s[p++];
            if (ch >= '@' && ch <= '~') { len = p - start; return true; }
        }
        len = s.Length - start;
        return true;
    }

    private static bool ReadOsc(string s, int p, int start, out int len)
    {
        while (p < s.Length)
        {
            if (s[p] == '\a') { len = p + 1 - start; return true; }
            if (s[p] == '\u001b' && p + 1 < s.Length && s[p + 1] == '\\') { len = p + 2 - start; return true; }
            p++;
        }
        len = s.Length - start;
        return true;
    }

    private static bool IsSgr(string s, int i, int n)
    {
        if (n <= 0 || i + n > s.Length) return false;
        if (s[i + n - 1] != 'm') return false;
        return s[i] == '\u009b' || (n >= 3 && s[i] == '\u001b' && s[i + 1] == '[');
    }

    private static bool IsResetSgr(string s, int i, int n)
    {
        int start = s[i] == '\u009b' ? i + 1 : i + 2;
        int end = i + n - 1;
        if (start > end) return false;
        if (start == end) return true;
        var param = s.Substring(start, end - start);
        foreach (var part in param.Split(';'))
        {
            if (part.Length == 0) continue;
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int v) || v != 0)
                return false;
        }
        return true;
    }
}
