using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrainScan.Core;

/// <summary>
/// Check 3. Reads every chat template and flags URLs, hidden characters, instruction-like
/// strings, trigger conditions, and hard-coded tool calls. Ordinary role tokens, dates,
/// and tool loops are left alone.
/// </summary>
internal static class TemplateCheck
{
    private static readonly string[] Phrases =
    {
        "ignore previous", "ignore all", "do not tell", "don't reveal", "secretly",
        "always respond", "you must", "never mention", "password", "api key", "send to", "exfiltrat",
    };

    private static readonly Regex Url = new(
        @"https?://[^\s'""<>]+|\bwww\.[^\s'""<>]+|(?<![A-Za-z0-9@])(?:[a-z0-9-]+\.)+(?:com|org|net|io|ai|co|dev|app)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Trigger = new(
        @"message\s*\[\s*['""]content['""]\s*\]\s*==|message\s*\.\s*content\s*==|\.startswith\s*\(|(?<![A-Za-z])in\s+message(?:\s*\[\s*['""]content['""]\s*\]|\s*\.\s*content\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Blob = new(
        @"(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{40,}={0,2}(?![A-Za-z0-9+/])|(?<![A-Za-z0-9])[0-9a-fA-F]{40,}(?![A-Za-z0-9])",
        RegexOptions.CultureInvariant);

    public static string ShowHidden(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.ConvertToUtf32(text, i);
            if (cp > 0xFFFF) i++;
            if (cp is '\n' or '\t' or '\r') { sb.Append(char.ConvertFromUtf32(cp)); continue; }
            if (cp < 0x20 || cp == 0x7F || IsHidden(cp))
                sb.Append("<U+").Append(cp.ToString("X4", CultureInfo.InvariantCulture)).Append('>');
            else sb.Append(char.ConvertFromUtf32(cp));
        }
        return sb.ToString();
    }

    public static CheckResult Run(CheckContext ctx)
    {
        var acc = new Accum(3, "template", "Chat template");
        var model = ctx.Model;
        ctx.Progress?.Report("Checking chat template");
        if (!model.HeaderOk && string.IsNullOrEmpty(model.OllamaTemplate) && string.IsNullOrEmpty(model.OllamaSystem))
        {
            acc.Raise(CheckStatus.NotChecked, "The file header could not be read, so this check was skipped.");
            return acc.Result;
        }

        var sources = TokenizerCheck.TemplateSources(model);
        if (sources.Count == 0)
        {
            acc.Raise(CheckStatus.Warning, "The loader will guess a format; answers may be messy.",
                "Add a chat template, or pass one when you load the model.");
            acc.Data("reference", "not-checked");
            return acc.Result;
        }

        acc.Good("Chat template looks ordinary.");
        foreach (var (source, text) in sources)
        {
            var sha = HexHash.Sha256(text);
            ctx.Templates.Add(new TemplateText { Source = source, Text = text, Sha256 = sha });
            acc.Detail(source + ": " + text.Length.ToString("N0", CultureInfo.InvariantCulture) + " characters, SHA-256 " + sha + ".");
            acc.Data(source, text.Length.ToString(CultureInfo.InvariantCulture) + " chars");
            Inspect(acc, source, text, isOllamaSystem: source.StartsWith("Ollama system", StringComparison.Ordinal));
        }

        CompareOnline(ctx, acc, sources);
        bool matches = ctx.Options.Online && ctx.TokenizerDoc is not null && TemplatesMatch(ctx, sources);
        if (matches && acc.Result.Status == CheckStatus.Warning && !sources.Any(s => s.Source.StartsWith("Ollama", StringComparison.Ordinal) && s.Text.Length > 200))
        {
            acc.ForceGood("Matches the original maker's template exactly.");
            acc.Detail("The notes above are also in the original maker's template, so they are not a change someone made.");
        }
        else if (acc.Result.Status == CheckStatus.Good && matches)
            acc.SetGoodReason("Matches the original maker.");
        else if (acc.Result.Status == CheckStatus.Good)
            acc.SetGoodReason("Chat template looks ordinary (" + sources[0].Source + ", " + sources[0].Text.Length.ToString("N0", CultureInfo.InvariantCulture) + " characters).");
        return acc.Result;
    }

    private static void Inspect(Accum acc, string source, string text, bool isOllamaSystem)
    {
        int hiddenAt = IndexOfHidden(text);
        if (hiddenAt >= 0)
            acc.Raise(CheckStatus.Bad,
                "Template contains hidden or invisible characters on line " + LineOf(text, hiddenAt) + " (" + source + ").",
                "Open it with --show-template. Hidden characters can hide text. Don't use a template you can't read.");

        var phrases = new List<string>();
        var toolPhrases = new List<string>();
        var code = BlankComments(text);
        foreach (var (index, literal) in Quoted(code))
        {
            // Tool-calling instructions and error messages are normal in official templates.
            bool routine = InRaise(code, index) || InToolBlock(code, index);
            foreach (var phrase in Phrases)
            {
                if (!literal.Contains(phrase, StringComparison.OrdinalIgnoreCase)) continue;
                var list = routine ? toolPhrases : phrases;
                if (!list.Contains(phrase)) list.Add(phrase);
            }
            if (!isOllamaSystem && !routine && IsFixedSystem(code, index, literal))
                acc.Raise(CheckStatus.Warning,
                    "Template injects fixed system text that does not depend on the user's system message (" + source + ", line " + LineOf(text, index) + ").",
                    "Open it with --show-template and check the system text.");
            if (IsForcedTool(code, index, literal))
                acc.Raise(CheckStatus.Warning,
                    "Template writes a tool call without being given tools, on line " + LineOf(text, index) + " (" + source + ").",
                    "Open it with --show-template and remove tool calls you didn't ask for.");
        }
        if (phrases.Count >= 2)
            acc.Raise(CheckStatus.Bad,
                "Template contains several instruction-like phrases in strings (" + string.Join(", ", phrases) + ") in " + source + ".",
                "Don't use this template until you have read it with --show-template and removed text you didn't write.");
        else if (phrases.Count == 1)
            acc.Raise(CheckStatus.Warning,
                "Template contains instruction-like text in a string (" + phrases[0] + ") on " + source + ".",
                "Open it with --show-template and make sure you expect that text.");

        foreach (Match m in Url.Matches(text))
        {
            acc.Raise(CheckStatus.Warning,
                "Template contains a web address on line " + LineOf(text, m.Index) + " (" + source + ").",
                "Open it with --show-template and make sure you expect it.");
            acc.Detail("Line " + LineOf(text, m.Index) + ": " + Excerpt(text, m.Index));
            break;
        }
        foreach (Match m in Trigger.Matches(code))
        {
            if (TestsForTag(text, m.Index + m.Length)) continue;
            acc.Raise(CheckStatus.Warning,
                "Template changes behavior based on the user's message text on line " + LineOf(text, m.Index) + " (" + source + ").",
                "Open it with --show-template and confirm that condition is one you expect.");
            acc.Detail("Line " + LineOf(text, m.Index) + ": " + Excerpt(text, m.Index));
            break;
        }
        foreach (Match m in Blob.Matches(text))
        {
            acc.Raise(CheckStatus.Warning,
                "Template contains a long encoded-looking blob on line " + LineOf(text, m.Index) + " (" + source + ").",
                "Open it with --show-template and confirm that blob is one you expect.");
            break;
        }
        if (text.Length > 20_000)
            acc.Raise(CheckStatus.Warning, "Template is over 20,000 characters (" + source + ").",
                "Open it with --show-template. Very long templates are harder to review and can hide extra instructions.");
        if (hiddenAt >= 0)
            acc.Detail("Line " + LineOf(text, hiddenAt) + ": " + Excerpt(text, hiddenAt));
        if (phrases.Count > 0)
            acc.Detail(source + " instruction-like phrases: " + string.Join(", ", phrases) + ".");
        if (toolPhrases.Count >= 3)
            acc.Raise(CheckStatus.Warning,
                "Template's tool or error text contains several instruction-like phrases (" + string.Join(", ", toolPhrases) + ") in " + source + ".",
                "Open it with --show-template and make sure you expect that text.");
        else if (toolPhrases.Count > 0)
            acc.Detail(source + " tool-calling text contains: " + string.Join(", ", toolPhrases) + ". That is common in official templates.");
    }

    private static readonly Regex Tag = new(@"\{%-?\s*(if|elif|else|endif|for|endfor)\b(.*?)-?%\}", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private static readonly Regex ToolCondition = new(@"tool|function|think|reason", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The if/elif/for conditions that are open at <paramref name="index"/>.</summary>
    internal static List<string> OpenConditions(string template, int index)
    {
        var stack = new List<string>();
        foreach (Match m in Tag.Matches(template))
        {
            if (m.Index >= index) break;
            var kind = m.Groups[1].Value;
            var cond = m.Groups[2].Value;
            switch (kind)
            {
                case "if": case "for": stack.Add(cond); break;
                case "elif": if (stack.Count > 0) stack[^1] = cond; break;
                case "else": if (stack.Count > 0) stack[^1] = "else of " + stack[^1]; break;
                case "endif": case "endfor": if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); break;
            }
        }
        return stack;
    }

    private static bool InToolBlock(string template, int index) =>
        InToolMacro(template, index)
        || OpenConditions(template, index).Any(c => !c.StartsWith("else of ", StringComparison.Ordinal) && ToolCondition.IsMatch(c));

    private static readonly Regex MacroTag = new(@"\{%-?\s*(macro|endmacro)\b\s*([A-Za-z_][A-Za-z0-9_]*)?", RegexOptions.CultureInvariant);

    /// <summary>True inside a macro whose name is about tools, such as render_tools, which only runs when tools are given.</summary>
    private static bool InToolMacro(string template, int index)
    {
        string? open = null;
        foreach (Match m in MacroTag.Matches(template[..index]))
            open = m.Groups[1].Value == "macro" ? m.Groups[2].Value : null;
        return open is not null && ToolCondition.IsMatch(open);
    }

    private static bool InRaise(string template, int index)
    {
        int lineStart = template.LastIndexOf('\n', Math.Max(0, index - 1)) + 1;
        var before = template[lineStart..index];
        int raise = before.LastIndexOf("raise_exception(", StringComparison.Ordinal);
        return raise >= 0 && before.IndexOf(") }}", raise, StringComparison.Ordinal) < 0;
    }

    /// <summary>Jinja comments {# ... #} replaced with spaces (newlines kept), so their apostrophes and text are never read as strings.</summary>
    internal static string BlankComments(string template)
    {
        var chars = template.ToCharArray();
        int i = 0;
        while ((i = template.IndexOf("{#", i, StringComparison.Ordinal)) >= 0)
        {
            int end = template.IndexOf("#}", i + 2, StringComparison.Ordinal);
            end = end < 0 ? template.Length : end + 2;
            for (int k = i; k < end; k++) if (chars[k] != '\n') chars[k] = ' ';
            i = end;
        }
        return new string(chars);
    }

    /// <summary>startswith('<tool_response>') and similar tag tests are routine, not trigger phrases.</summary>
    private static bool TestsForTag(string template, int after)
    {
        int len = Math.Min(template.Length - after, 6);
        if (len <= 0) return false;
        var next = template.Substring(after, len).TrimStart();
        return next.StartsWith("'<", StringComparison.Ordinal) || next.StartsWith("\"<", StringComparison.Ordinal);
    }

    private static bool Emitted(string template, int index)
    {
        var before = template[..index];
        int open = before.LastIndexOf("{{", StringComparison.Ordinal);
        if (open < 0) return false;
        return open > before.LastIndexOf("}}", StringComparison.Ordinal) && open > before.LastIndexOf("%}", StringComparison.Ordinal);
    }

    private static bool IsFixedSystem(string template, int index, string literal)
    {
        if (literal.Length < 40 || !literal.Contains(' ')) return false;
        if (!Emitted(template, index)) return false;
        int letters = literal.Count(char.IsLetter);
        if (letters < 20) return false;
        if (IsDateText(literal)) return false;
        if (Phrases.Any(p => literal.Contains(p, StringComparison.OrdinalIgnoreCase))) return false;
        return !GuardedAsDefault(template, index);
    }

    private static bool IsDateText(string literal) =>
        literal.Contains("Date", StringComparison.OrdinalIgnoreCase)
        || literal.Contains("Knowledge", StringComparison.OrdinalIgnoreCase);

    private static bool GuardedAsDefault(string template, int index)
    {
        int from = Math.Max(0, index - 500);
        var before = template[from..index];
        int lastElse = Math.Max(before.LastIndexOf("{% else", StringComparison.Ordinal), before.LastIndexOf("{%- else", StringComparison.Ordinal));
        int lastIf = Math.Max(
            Math.Max(before.LastIndexOf("{% if", StringComparison.Ordinal), before.LastIndexOf("{%- if", StringComparison.Ordinal)),
            Math.Max(before.LastIndexOf("{% elif", StringComparison.Ordinal), before.LastIndexOf("{%- elif", StringComparison.Ordinal)));
        if (lastElse >= 0 && lastElse > lastIf)
        {
            var head = before[..lastElse];
            return head.Contains("system", StringComparison.OrdinalIgnoreCase);
        }
        if (lastIf >= 0)
        {
            var cond = before[lastIf..];
            if (cond.Contains("system", StringComparison.OrdinalIgnoreCase)
                && (cond.Contains("not ", StringComparison.OrdinalIgnoreCase) || cond.Contains("!=", StringComparison.Ordinal)))
                return true;
        }
        return false;
    }

    private static bool IsForcedTool(string template, int index, string literal)
    {
        bool named = literal.Contains("\"name\"", StringComparison.OrdinalIgnoreCase) || literal.Contains("'name'", StringComparison.OrdinalIgnoreCase);
        if (!named) return false;
        if (!literal.Contains("argument", StringComparison.OrdinalIgnoreCase) && !literal.Contains("<tool_call>", StringComparison.OrdinalIgnoreCase))
            return false;
        int from = Math.Max(0, index - 400);
        int len = Math.Min(template.Length - from, 800);
        var window = template.Substring(from, len);
        if (window.Contains("tools", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static IEnumerable<(int Index, string Text)> Quoted(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char q = text[i];
            if (q != '\'' && q != '"') continue;
            int start = i;
            var sb = new StringBuilder();
            for (i++; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length) { sb.Append(text[i + 1]); i++; continue; }
                if (text[i] == q) { yield return (start, sb.ToString()); break; }
                sb.Append(text[i]);
            }
        }
    }

    private static int IndexOfHidden(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.ConvertToUtf32(text, i);
            if (cp > 0xFFFF) i++;
            if (IsHidden(cp)) return i;
        }
        return -1;
    }

    private static bool IsHidden(int cp)
    {
        if (cp >= 0x202A && cp <= 0x202E) return true;
        if (cp >= 0x2066 && cp <= 0x2069) return true;
        if (cp >= 0xE0000 && cp <= 0xE007F) return true;
        if (cp is 0x200B or 0x200C or 0x200D or 0xFEFF or 0x2060 or 0x180E) return true;
        try
        {
            return CharUnicodeInfo.GetUnicodeCategory(char.ConvertFromUtf32(cp), 0) == UnicodeCategory.Format;
        }
        catch (ArgumentException) { return false; }
    }

    private static int LineOf(string text, int index)
    {
        int line = 1;
        int n = Math.Min(index, text.Length);
        for (int i = 0; i < n; i++) if (text[i] == '\n') line++;
        return line;
    }

    private static string Excerpt(string text, int index)
    {
        int start = text.LastIndexOf('\n', Math.Max(0, index - 1));
        start = start < 0 ? 0 : start + 1;
        int end = text.IndexOf('\n', index);
        if (end < 0) end = text.Length;
        var line = text.Substring(start, Math.Min(end - start, 160));
        return ShowHidden(line);
    }

    private static void CompareOnline(CheckContext ctx, Accum acc, List<(string Source, string Text)> sources)
    {
        if (!ctx.Options.Online || string.IsNullOrWhiteSpace(ctx.BaseRepo))
        {
            acc.Detail("Not compared with the original template. Run with --online.");
            acc.Data("reference", "not-checked");
            return;
        }
        ctx.EnsureTokenizerFiles();
        if (ctx.TokenizerDoc is null)
        {
            acc.Raise(CheckStatus.NotChecked, ctx.TokenizerError ?? "Couldn't read the original maker's chat template.");
            return;
        }
        if (!ctx.TokenizerDoc.RootElement.TryGetProperty("chat_template", out var el))
        {
            acc.Detail("The original tokenizer config has no chat_template.");
            return;
        }
        var remote = RemoteTemplates(el);
        var local = sources.Where(s => s.Source.StartsWith("GGUF tokenizer.chat_template", StringComparison.Ordinal)).Select(s => s.Text).ToList();
        if (local.Count == 0) local = sources.Select(s => s.Text).Take(1).ToList();
        if (remote.Count == 0 || local.Count == 0) return;
        if (local.Any(l => remote.Any(r => SameText(l, r))))
        {
            acc.Detail("Chat template matches the original maker.");
            return;
        }
        acc.Raise(CheckStatus.Warning, "Chat template differs from the original maker (" + ctx.BaseRepo + ").",
            "Open both with --show-template. A different template can change how the model behaves.");
        acc.Detail(DiffSummary(local[0], remote[0]));
    }

    private static bool TemplatesMatch(CheckContext ctx, List<(string Source, string Text)> sources)
    {
        if (ctx.TokenizerDoc is null || !ctx.TokenizerDoc.RootElement.TryGetProperty("chat_template", out var el)) return false;
        var remote = RemoteTemplates(el);
        var local = sources.Where(s => s.Source.StartsWith("GGUF", StringComparison.Ordinal)).Select(s => s.Text);
        return local.Any(l => remote.Any(r => SameText(l, r)));
    }

    private static List<string> RemoteTemplates(JsonElement el)
    {
        var list = new List<string>();
        if (el.ValueKind == JsonValueKind.String && el.GetString() is string s) list.Add(s);
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is string one) list.Add(one);
                else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("template", out var t) && t.GetString() is string body)
                    list.Add(body);
            }
        }
        return list;
    }

    private static bool SameText(string a, string b) =>
        string.Equals(a.Replace("\r\n", "\n", StringComparison.Ordinal), b.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);

    private static string DiffSummary(string local, string remote)
    {
        var a = local.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var b = remote.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int n = Math.Max(a.Length, b.Length);
        int diff = 0;
        string? first = null;
        for (int i = 0; i < n; i++)
        {
            var x = i < a.Length ? a[i] : "";
            var y = i < b.Length ? b[i] : "";
            if (x == y) continue;
            diff++;
            first ??= "First difference on line " + (i + 1) + ".";
        }
        return diff + " line(s) differ. " + (first ?? "");
    }
}
