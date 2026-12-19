using System.Globalization;
using System.Text;

namespace BrainScan.Core;

/// <summary>
/// Sanitizes untrusted model-derived text before printing to terminals or writing Markdown reports.
/// Neutralizes C0/C1 control characters (including ANSI ESC/CSI), DEL, Unicode bidi overrides/isolates,
/// zero-width/invisible characters, and Unicode tag characters. JSON output uses Utf8JsonWriter directly.
/// </summary>
public static class TextSanitizer
{
    public static bool IsBadControlOrBidi(int cp, bool allowNewlines)
    {
        if (allowNewlines && cp is '\n' or '\r' or '\t') return false;
        if (cp < 0x20 || cp == 0x7F) return true;
        if (cp is >= 0x80 and <= 0x9F) return true; // C1 controls (incl. U+009B CSI)
        if (cp is 0x00AD or 0x061C or 0xFEFF) return true;
        if (cp is >= 0x200B and <= 0x200F) return true; // zero-width & LRM/RLM
        if (cp is >= 0x202A and <= 0x202E) return true; // bidi embedding/override
        if (cp is >= 0x2060 and <= 0x2069) return true; // invisible & bidi isolate
        if (cp is >= 0xE0000 and <= 0xE007F) return true; // tag characters
        return false;
    }

    public static bool ContainsBadControlOrBidi(string? text, bool allowNewlines = true)
    {
        if (string.IsNullOrEmpty(text)) return false;
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])
                ? char.ConvertToUtf32(text, i++)
                : text[i];
            if (IsBadControlOrBidi(cp, allowNewlines)) return true;
        }
        return false;
    }

    public static string Clean(string? text, bool preserveNewlines = false)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])
                ? char.ConvertToUtf32(text, i++)
                : text[i];
            if (IsBadControlOrBidi(cp, preserveNewlines))
                sb.Append("<U+").Append(cp.ToString("X4", CultureInfo.InvariantCulture)).Append('>');
            else
                sb.Append(cp > 0xFFFF ? char.ConvertFromUtf32(cp) : (char)cp);
        }
        return sb.ToString();
    }

    public static string CleanMarkdown(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])
                ? char.ConvertToUtf32(text, i++)
                : text[i];
            if (IsBadControlOrBidi(cp, allowNewlines: false))
                sb.Append("&lt;U+").Append(cp.ToString("X4", CultureInfo.InvariantCulture)).Append("&gt;");
            else if (cp == '<') sb.Append("&lt;");
            else if (cp == '>') sb.Append("&gt;");
            else if (cp == '[') sb.Append("\\[");
            else if (cp == ']') sb.Append("\\]");
            else if (cp == '|') sb.Append("\\|");
            else sb.Append(cp > 0xFFFF ? char.ConvertFromUtf32(cp) : (char)cp);
        }
        return sb.ToString();
    }

    /// <summary>Returns a backtick fence strictly longer than any backtick run in <paramref name="content"/>.</summary>
    public static string MarkdownFence(string content)
    {
        int maxRun = 0, run = 0;
        foreach (char c in content)
        {
            if (c == '`') { run++; if (run > maxRun) maxRun = run; }
            else run = 0;
        }
        return new string('`', Math.Max(3, maxRun + 1));
    }
}