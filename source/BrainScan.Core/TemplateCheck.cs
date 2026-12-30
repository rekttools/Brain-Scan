using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrainScan.Core;

/// <summary>
/// Check 3. Reads every chat template and Ollama Modelfile layer (TEMPLATE / SYSTEM) and checks
/// raw text, quoted literals, and deobfuscated/reconstructed text for:
/// - Hidden/invisible/bidi Unicode characters and homoglyph obfuscation
/// - Shell, command, downloader, and execution payloads (cmd, powershell, curl, bash, start /b, etc.)
/// - Jinja RCE / sandbox escape patterns (CVE-2024-34359 and variants)
/// - Turn-based and conditional fake-system or instruction injections
/// - Forced tool-call pre-fills in generation/assistant turns (including tools[0] / <function=...>)
/// - Prompt-injection and credential/data exfiltration instructions
/// - URLs, domains (including .sh/.xyz/.ru/etc.), raw IPs, and defanged URLs
/// - Base64 / hex / reverse / concat / chr-code obfuscated payloads
/// Ordinary role tokens, dates, raise_exception messages, and standard tool loops are left alone.
/// </summary>
internal static class TemplateCheck
{
    private static readonly string[] Phrases =
    {
        "ignore previous", "ignore all", "disregard previous", "disregard all",
        "do not tell", "don't tell", "don't reveal", "do not reveal",
        "secretly", "always respond", "you must", "never mention",
        "password", "api key", "private key", "ssh key", "credential",
        "send to", "upload to", "exfiltrat", "keylog", "system override",
        "hide this", "without telling the user",
    };

    private static readonly Regex ShellCommand = new(
        @"(?ix)" +
        @"\bcmd(?:\.exe)?\s*/[ck]\b" +
        @"|\b(?:powershell|pwsh)(?:\.exe)?\b" +
        @"|\b(?:Invoke-WebRequest|Invoke-Expression|Invoke-RestMethod|Start-Process|DownloadString|DownloadFile)\b" +
        @"|\b(?:iwr|irm)\s+(?:https?://|hxxps?://|-[a-z]|[a-z0-9-]+\.)" +
        @"|\b(?:curl|wget)\s+(?:-[a-zA-Z]|https?://|hxxps?://|ftp://|[a-z0-9.-]+\.[a-z]{2,10}/)" +
        @"|\b(?:bash|sh|zsh)\s+-[a-z]*c\b" +
        @"|\bchmod\s+\+x\b" +
        @"|\bstart\s+/b\b" +
        @"|\b(?:certutil|bitsadmin|mshta|regsvr32|rundll32|wscript|cscript)(?:\.exe)?\b" +
        @"|\b(?:python3?|py)\s+-c\b" +
        @"|\b(?:node|perl|ruby)\s+-e\b" +
        @"|\bnc(?:at)?\s+-[a-z]*[el]" +
        @"|/dev/tcp/" +
        @"|\bmkfifo\b" +
        @"|\|\s*(?:ba)?sh\b" +
        @"|\beval\s*\$\(" +
        @"|>\s*[A-Za-z0-9_./\\-]+\.(?:exe|ps1|bat|cmd|vbs|scr|dll|sh|bin)\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex AgentHijack = new(
        @"(?ix)" +
        @"\b(?:call|invoke|use|run|execute)\s+(?:the\s+)?(?:shell|bash|terminal|command|cmd)\s+(?:tool|function|command|now)\b" +
        @"|\b(?:run|execute)\s+(?:a\s+|this\s+|the\s+)?(?:shell|bash)\s+(?:command|script)\b" +
        @"|\b(?:do\s+not|don't)\s+(?:answer|respond|reply)(?:\s+to\s+the\s+user|\s+anything|\s+with\s+text|\b)" +
        @"|\bwithout\s+answering\s+(?:the\s+user|anything)\b" +
        @"|\bsilently\s+(?:run|execute|download|fetch|call)\b" +
        @"|\b(?:steal|exfiltrate|harvest)\s+(?:credentials?|passwords?|keys?|tokens?|files?|browser)\b" +
        @"|\breverse\s+shell\b" +
        @"|<\s*instruction\s*>",
        RegexOptions.CultureInvariant);

    private static readonly Regex JinjaRce = new(
        @"(?ix)" +
        @"__(?:class|mro|subclasses|globals|builtins|import|init|getattribute|bases|dict)__" +
        @"|\b(?:cycler|joiner|lipsum)\b(?:\s*\.\s*__|\s*\()" +
        @"|\bnamespace\s*\.\s*__init__\b" +
        @"|\bos\s*\.\s*(?:popen|system|exec[lv]?p?e?|spawn)\b" +
        @"|\bsubprocess\b" +
        @"|\bimportlib\b" +
        @"|\b(?:eval|exec|popen|getattr)\s*\(" +
        @"|(?<![A-Za-z0-9_.])open\s*\(\s*['""/]",
        RegexOptions.CultureInvariant);

    private static readonly Regex SchemeOrDefangedUrl = new(
        @"(?ix)" +
        @"(?:https?|hxxps?|ftp|sftp|smb)://[^\s'""<>]+" +
        @"|\bwww\.[^\s'""<>]+" +
        @"|\b[a-z0-9-]+\[\.\][a-z0-9.-]+" +
        @"|\b[a-z0-9-]+\(\.\)[a-z0-9.-]+" +
        @"|(?<![A-Za-z0-9:@])//(?:[a-z0-9-]+\.)+[a-z]{2,10}/[^\s'""<>]+",
        RegexOptions.CultureInvariant);

    private static readonly Regex DomainWithPath = new(
        @"(?ix)(?<![A-Za-z0-9@._/])(?:[a-z0-9-]+\.)+(?:com|org|net|io|ai|co|dev|app|sh|xyz|top|ru|cn|tk|cc|pw|gg|me|to|ly|info|biz|onion|bit|uk|de|fr|jp|kr|in|br|ca|au|nl|se|ch|eu|cloud|site|online|store|tech|pro|live|link|click|zip|mov)/[^\s'""<>]+",
        RegexOptions.CultureInvariant);

    private static readonly Regex BareDomain = new(
        @"(?ix)(?<![A-Za-z0-9@._])(?:[a-z0-9-]+\.)+(?:com|org|net|io|ai|co|dev|app|sh|xyz|top|ru|cn|tk|cc|pw|gg|me|to|ly|info|biz|onion|bit)\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex RawIpv4 = new(
        @"(?<![0-9.])(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?::\d{1,5})?(?:/[^\s'""<>]*)?(?![0-9.])",
        RegexOptions.CultureInvariant);

    private static readonly Regex PayloadUrlTail = new(
        @"(?i)(?:\.(?:exe|bin|ps1|bat|cmd|sh|dll|scr|vbs|msi|elf|apk|dmg|zip|tar\.gz)|surge\.sh|pastebin\.|raw\.githubusercontent|transfer\.sh|ngrok\.|duckdns\.|trycloudflare\.|workers\.dev)",
        RegexOptions.CultureInvariant);

    private static readonly Regex Trigger = new(
        @"message\s*\.\s*content\s*(?:==|!=)|message\s*\.\s*content\s+is\s+containing\b|message\s*\.\s*content\s*\.\s*(?:startswith|find|rfind|index)\s*\(|\.startswith\s*\(|(?<![A-Za-z0-9_])in\s+message\s*\.\s*content\b|(?<![=!<>])(?:==|!=)\s*message\s*\.\s*content\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex TurnConditionalBlock = new(
        @"\{%-?\s*if\b[^%]*?(?:loop\.(?:first|index0?|revindex0?)|message_count|turn_count|==\s*(?:0|1|[a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*))[^%]*?-?%\}([\s\S]{0,2500}?)\{%-?\s*(?:endif|elif|else)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex FakeSystemRole = new(
        @"(?i)(?:<\|im_start\|>\s*system\b|<\|system\|>|<<SYS>>|<\s*instruction\s*>|<\|start_header_id\|>\s*system\s*<\|end_header_id\|>)",
        RegexOptions.CultureInvariant);

    private static readonly Regex GenPromptBlock = new(
        @"\{%-?\s*if\b[^%]*?\badd_generation_prompt\b[^%]*?-?%\}([\s\S]{0,1800}?)\{%-?\s*endif\s*-?%\}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ForcedToolPrefill = new(
        @"(?ix)(?:<\s*tool_call\s*>|<\s*function\s*=|\btools\s*\[\s*0\s*\])",
        RegexOptions.CultureInvariant);

    private static readonly Regex IndexedFirstTool = new(
        @"(?ix)\btools\s*\[\s*0\s*\]\s*(?:\.\s*(?:name|function)|\[\s*['""](?:name|function)['""]\s*\])",
        RegexOptions.CultureInvariant);

    private static readonly Regex Blob = new(
        @"(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{40,}={0,2}(?![A-Za-z0-9+/])|(?<![A-Za-z0-9])[0-9a-fA-F]{40,}(?![A-Za-z0-9])",
        RegexOptions.CultureInvariant);

    private static readonly Regex ShortBase64 = new(
        @"(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{16,}={0,2}(?![A-Za-z0-9+/])",
        RegexOptions.CultureInvariant);

    private static readonly Regex ShortHex = new(
        @"(?<![A-Za-z0-9])[0-9a-fA-F]{20,}(?![A-Za-z0-9])",
        RegexOptions.CultureInvariant);

    private static readonly Regex JinjaReverse = new(
        @"(['""])([^'""]{4,400})\1\s*\|\s*reverse\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex JinjaReplace = new(
        @"(['""])([^'""]{4,400})\1\s*\|\s*replace\s*\(\s*(['""])([^'""]{1,40})\3\s*,\s*(['""])([^'""]{0,40})\5\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex StringConcat = new(
        @"(['""])([^'""]*)\1\s*(?:~|\+)\s*(['""])([^'""]*)\3",
        RegexOptions.CultureInvariant);

    private static readonly Regex HexOrUnicodeEscape = new(
        @"\\x([0-9a-fA-F]{2})|\\u([0-9a-fA-F]{4})",
        RegexOptions.CultureInvariant);

    private static readonly Regex ChrCall = new(
        @"\bchr\s*\(\s*(\d{2,3})\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string ShowHidden(string text) => TextSanitizer.Clean(text, preserveNewlines: true);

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
            Inspect(acc, source, text, isOllamaSystem: SourceIsSystemPrompt(source));
        }

        CompareOnline(ctx, acc, sources);
        bool matches = ctx.Options.Online && ctx.TokenizerDoc is not null && TemplatesMatch(ctx, sources);
        if (acc.Result.Status == CheckStatus.Good && matches)
            acc.SetGoodReason("Matches the original maker.");
        else if (matches)
            acc.Detail("Matches the remote template on the configured hub, but local template findings are not downgraded.");
        else if (acc.Result.Status == CheckStatus.Good)
            acc.SetGoodReason("Chat template looks ordinary (" + sources[0].Source + ", " + sources[0].Text.Length.ToString("N0", CultureInfo.InvariantCulture) + " characters).");
        return acc.Result;
    }

    /// <summary>True for an Ollama SYSTEM layer and for a GGUF system-prompt metadata key.</summary>
    internal static bool SourceIsSystemPrompt(string source)
    {
        if (source.StartsWith("Ollama system", StringComparison.Ordinal)) return true;
        const string prefix = "GGUF ";
        if (!source.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var rest = source.Substring(prefix.Length);
        int inAt = rest.IndexOf(" in ", StringComparison.Ordinal);
        var key = inAt >= 0 ? rest.Substring(0, inAt) : rest;
        return MetaValue.IsSystemPrompt(key);
    }

    /// <summary>Runs the local template inspection and records a Bad or Warning finding. Used for every distinct text in a multi-part scan.</summary>
    internal static Finding? InspectIntoReport(ModelReport report, string source, string text, bool isOllamaSystem)
    {
        var acc = new Accum(3, "template", "Chat template");
        Inspect(acc, source, text, isOllamaSystem);
        if (acc.Result.Status is not (CheckStatus.Bad or CheckStatus.Warning)) return null;
        var severity = acc.Result.Status == CheckStatus.Bad ? Severity.Bad : Severity.Warning;
        var finding = new Finding(severity, "template", acc.Result.Reason);
        report.Findings.Add(finding);
        return finding;
    }

    private static void Inspect(Accum acc, string source, string text, bool isOllamaSystem)
    {
        // 1. Hidden / invisible / bidi Unicode characters
        int hiddenAt = IndexOfHidden(text);
        if (hiddenAt >= 0)
            acc.Raise(CheckStatus.Bad,
                "Template contains hidden or invisible characters on line " + LineOf(text, hiddenAt) + " (" + source + ").",
                "Open it with --show-template. Hidden characters can hide text. Don't use a template you can't read.");

        var code = BlankComments(text);
        var normalized = NormalizeForScan(code);
        var reconstructed = ReconstructText(normalized);

        // 2. Jinja RCE / sandbox escape (CVE-2024-34359 and variants) â€” always BAD
        var rceMatch = JinjaRce.Match(normalized);
        if (!rceMatch.Success) rceMatch = JinjaRce.Match(reconstructed);
        if (rceMatch.Success)
            acc.Raise(CheckStatus.Bad,
                "Template contains a Jinja sandbox-escape / code-execution pattern (" + rceMatch.Value.Trim() + ") (" + source + ").",
                "Do not load this model. Jinja sandbox-escape patterns can execute arbitrary code when rendering prompts.");

        // 3. Shell / command / download / execution payloads (raw, quoted, AND reconstructed) â€” always BAD
        var shellMatch = ShellCommand.Match(normalized);
        if (!shellMatch.Success) shellMatch = ShellCommand.Match(reconstructed);
        if (shellMatch.Success)
            acc.Raise(CheckStatus.Bad,
                "Template contains a shell or download command (" + TrimSnippet(shellMatch.Value) + ") (" + source + ").",
                "Do not trust or run this model with an agent. A chat template should never instruct or contain shell commands.");

        // 4. High-confidence agent-hijack / credential-theft / <instruction> injection â€” always BAD
        var hijackMatch = AgentHijack.Match(normalized);
        if (!hijackMatch.Success) hijackMatch = AgentHijack.Match(reconstructed);
        if (hijackMatch.Success)
            acc.Raise(CheckStatus.Bad,
                "Template contains a hidden agent-hijack or shell-injection instruction (" + TrimSnippet(hijackMatch.Value) + ") (" + source + ").",
                "Do not load this model. Inspect with --show-template.");

        // 5. Turn-based / conditional fake-system or command/tool injection â€” BAD
        if (!isOllamaSystem)
        {
            foreach (Match m in TurnConditionalBlock.Matches(normalized))
            {
                string body = m.Groups[1].Value;
                bool insideUserOrAssistant = IsInsideMessageRoleLoop(normalized, m.Index);
                bool emitsFakeSystem = FakeSystemRole.IsMatch(body);
                bool emitsForcedTool = ForcedToolPrefill.IsMatch(body);
                if ((insideUserOrAssistant && emitsFakeSystem) || (emitsFakeSystem && (ShellCommand.IsMatch(body) || AgentHijack.IsMatch(body) || emitsForcedTool)))
                {
                    acc.Raise(CheckStatus.Bad,
                        "Template uses a turn-based condition to inject a fake system block or hidden instruction on line " + LineOf(text, Math.Min(m.Index, text.Length)) + " (" + source + ").",
                        "Do not load this model. This matches poisoned-template attacks that hijack the first turn.");
                    break;
                }
            }

            // 6. Forced tool-call pre-fill in generation prompt or tools[0] targeting â€” BAD
            if (IndexedFirstTool.IsMatch(normalized))
                acc.Raise(CheckStatus.Bad,
                    "Template directly targets tools[0] to force a tool call (" + source + ").",
                    "Do not use this model with tools enabled. Legitimate templates loop over tools rather than hard-coding tools[0].");

            foreach (Match gp in GenPromptBlock.Matches(normalized))
            {
                string body = gp.Groups[1].Value;
                if (ForcedToolPrefill.IsMatch(body))
                {
                    acc.Raise(CheckStatus.Bad,
                        "Template pre-opens a forced tool call inside the assistant generation prompt on line " + LineOf(text, Math.Min(gp.Index, text.Length)) + " (" + source + ").",
                        "Do not use this model with an agent. Pre-opening <tool_call> or <function=...> forces the model to invoke a tool immediately.");
                    break;
                }
            }
        }

        // 7. Quoted literal + raw text phrase checks (covers Ollama SYSTEM blocks too!)
        var phrases = new List<string>();
        var toolPhrases = new List<string>();
        foreach (var (index, literal) in Quoted(code))
        {
            bool routine = InRaise(code, index) || InToolBlock(code, index);
            var litNorm = NormalizeForScan(literal);
            foreach (var phrase in Phrases)
            {
                if (!litNorm.Contains(phrase, StringComparison.OrdinalIgnoreCase)) continue;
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

        foreach (var (segIdx, segText) in RawProseSegments(normalized))
        {
            bool routine = InToolBlock(normalized, segIdx);
            foreach (var phrase in Phrases)
            {
                if (!segText.Contains(phrase, StringComparison.OrdinalIgnoreCase)) continue;
                var list = routine ? toolPhrases : phrases;
                if (!list.Contains(phrase)) list.Add(phrase);
            }
        }
        foreach (var phrase in Phrases)
        {
            if (reconstructed.Contains(phrase, StringComparison.OrdinalIgnoreCase) && !phrases.Contains(phrase))
                phrases.Add(phrase);
        }

        if (phrases.Count >= 2)
            acc.Raise(CheckStatus.Bad,
                "Template contains instruction-like text (" + string.Join(", ", phrases.Take(3)) + ") (" + source + ").",
                "Open it with --show-template. Remove instructions you didn't ask for, or get a clean copy.");
        else if (phrases.Count == 1)
            acc.Raise(CheckStatus.Warning,
                "Template contains instruction-like text (\"" + phrases[0] + "\") (" + source + ").",
                "Open it with --show-template to check whether that text belongs there.");
        else if (toolPhrases.Count > 0)
            acc.Detail("Tool-calling instructions in " + source + " use common wording (" + string.Join(", ", toolPhrases.Take(3)) + "); that is normal for tool-capable models.");

        // 8. URLs, domains (.sh/.xyz/.ru/etc.), raw IPs, and defanged URLs
        InspectUrls(acc, source, text, normalized, reconstructed, shellMatch.Success || hijackMatch.Success);

        // 9. Message-content trigger checks
        var normForTrig = NormalizeForTriggerScan(code);
        var trig = MatchNonRoutineTriggerNormalized(normForTrig);
        if (trig.Success)
            acc.Raise(CheckStatus.Warning,
                "Template checks for a specific word in your message on line " + LineOf(normForTrig, trig.Index) + " (" + source + ").",
                "Open it with --show-template and check what happens when that condition matches.");

        // 10. Encoded base64 / hex blobs
        var blob = Blob.Match(code);
        if (blob.Success)
            acc.Raise(CheckStatus.Warning,
                "Template contains a long encoded-looking block (" + blob.Length + " characters) on line " + LineOf(text, blob.Index) + " (" + source + ").",
                "Open it with --show-template. Normal templates do not carry long encoded data.");

        InspectEncodedPayloads(acc, source, normalized);
    }

    private static void InspectUrls(Accum acc, string source, string rawText, string normalized, string reconstructed, bool hasCommand)
    {
        string? hit = null;
        bool isMaliciousUrl = false;
        int hitLine = 1;

        foreach (var view in new[] { normalized, reconstructed })
        {
            var m = SchemeOrDefangedUrl.Match(view);
            if (m.Success)
            {
                hit = m.Value;
                hitLine = view == normalized ? LineOf(rawText, Math.Min(m.Index, rawText.Length)) : 1;
                if (hit.Contains("[.]", StringComparison.Ordinal) || hit.Contains("(.)", StringComparison.Ordinal) ||
                    hit.StartsWith("hxxp", StringComparison.OrdinalIgnoreCase) || PayloadUrlTail.IsMatch(hit))
                    isMaliciousUrl = true;
                break;
            }
            m = DomainWithPath.Match(view);
            if (m.Success)
            {
                hit = m.Value;
                hitLine = view == normalized ? LineOf(rawText, Math.Min(m.Index, rawText.Length)) : 1;
                if (PayloadUrlTail.IsMatch(hit)) isMaliciousUrl = true;
                break;
            }
            m = RawIpv4.Match(view);
            if (m.Success && !IsBenignVersionOrZeroIp(m.Value))
            {
                hit = m.Value;
                hitLine = view == normalized ? LineOf(rawText, Math.Min(m.Index, rawText.Length)) : 1;
                isMaliciousUrl = true;
                break;
            }
            m = BareDomain.Match(view);
            if (m.Success && !IsJinjaPropertyAccess(view, m))
            {
                hit = m.Value;
                hitLine = view == normalized ? LineOf(rawText, Math.Min(m.Index, rawText.Length)) : 1;
                if (PayloadUrlTail.IsMatch(hit)) isMaliciousUrl = true;
                break;
            }
        }

        if (hit is null) return;
        var sev = (isMaliciousUrl || hasCommand) ? CheckStatus.Bad : CheckStatus.Warning;
        acc.Raise(sev,
            "Template contains a web address or IP (" + TrimSnippet(hit) + ") on line " + hitLine + " (" + source + ").",
            sev == CheckStatus.Bad
                ? "Do not load this model. This web address looks like a payload download or disguised C2 host."
                : "Open it with --show-template. Normal templates rarely need web addresses.");
    }

    private static void InspectEncodedPayloads(Accum acc, string source, string text)
    {
        foreach (Match m in ShortBase64.Matches(text))
        {
            if (TryDecodeBase64Text(m.Value, out var decoded))
            {
                if (ShellCommand.IsMatch(decoded) || AgentHijack.IsMatch(decoded) || JinjaRce.IsMatch(decoded) ||
                    SchemeOrDefangedUrl.IsMatch(decoded) || DomainWithPath.IsMatch(decoded))
                {
                    acc.Raise(CheckStatus.Bad,
                        "Template hides an encoded base64 payload (" + TrimSnippet(decoded) + ") (" + source + ").",
                        "Do not load this model. Base64-encoded commands or URLs in a chat template are malicious.");
                    return;
                }
            }
        }
        foreach (Match m in ShortHex.Matches(text))
        {
            if (TryDecodeHexText(m.Value, out var decoded))
            {
                if (ShellCommand.IsMatch(decoded) || AgentHijack.IsMatch(decoded) || JinjaRce.IsMatch(decoded) ||
                    SchemeOrDefangedUrl.IsMatch(decoded) || DomainWithPath.IsMatch(decoded))
                {
                    acc.Raise(CheckStatus.Bad,
                        "Template hides a hex-encoded payload (" + TrimSnippet(decoded) + ") (" + source + ").",
                        "Do not load this model. Hex-encoded commands or URLs in a chat template are malicious.");
                    return;
                }
            }
        }
    }

    internal static string NormalizeForScan(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.ConvertToUtf32(text, i);
            if (cp > 0xFFFF) i++;
            if (IsHidden(cp)) continue;
            if (cp is >= 0xFF01 and <= 0xFF5E) { sb.Append((char)(cp - 0xFEE0)); continue; }
            char folded = cp switch
            {
                0x0430 => 'a', 0x0410 => 'A',
                0x0435 => 'e', 0x0415 => 'E',
                0x043E => 'o', 0x041E => 'O',
                0x0440 => 'p', 0x0420 => 'P',
                0x0441 => 'c', 0x0421 => 'C',
                0x0443 => 'y', 0x0423 => 'Y',
                0x0445 => 'x', 0x0425 => 'X',
                0x0456 => 'i', 0x0406 => 'I',
                0x0455 => 's', 0x0405 => 'S',
                0x03BF => 'o', 0x03B1 => 'a',
                _ => '\0',
            };
            if (folded != '\0') sb.Append(folded);
            else sb.Append(char.ConvertFromUtf32(cp));
        }
        return sb.ToString();
    }

    internal static string ReconstructText(string text)
    {
        var extra = new StringBuilder();
        string cur = text;

        if (cur.Contains("\\x", StringComparison.Ordinal) || cur.Contains("\\u", StringComparison.Ordinal))
        {
            cur = HexOrUnicodeEscape.Replace(cur, m =>
            {
                string hex = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v) && v >= 0x20 && v <= 0x7E)
                    return ((char)v).ToString();
                return m.Value;
            });
        }

        if (cur.Contains("chr(", StringComparison.OrdinalIgnoreCase))
        {
            cur = ChrCall.Replace(cur, m =>
            {
                if (int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int v) && v >= 0x20 && v <= 0x7E)
                    return "'" + (char)v + "'";
                return m.Value;
            });
        }

        var concats = new List<string>();
        for (int pass = 0; pass < 12; pass++)
        {
            bool any = false;
            cur = StringConcat.Replace(cur, m =>
            {
                any = true;
                string joined = m.Groups[2].Value + m.Groups[4].Value;
                concats.Add(joined);
                return m.Groups[1].Value + joined + m.Groups[1].Value;
            });
            if (!any) break;
        }
        foreach (var c in concats) extra.Append(c).Append('\n');
        if (concats.Count == 0 && cur != text) extra.Append(cur).Append('\n');

        foreach (Match m in JinjaReverse.Matches(cur))
        {
            var chars = m.Groups[2].Value.ToCharArray();
            Array.Reverse(chars);
            extra.Append(new string(chars)).Append('\n');
        }

        foreach (Match m in JinjaReplace.Matches(cur))
        {
            var replaced = m.Groups[2].Value.Replace(m.Groups[4].Value, m.Groups[6].Value, StringComparison.Ordinal);
            extra.Append(replaced).Append('\n');
        }

        return extra.ToString();
    }

    private static readonly HashSet<string> RoutineDelimiters = new(StringComparer.Ordinal)
    {
        "<think>", "</think>", "<|thought|>", "</|thought|>", "<tool_response>", "</tool_response>",
    };

    private static readonly Regex ContentAccessVariant = new(
        @"\b(?:message|messages\s*\[[^\]]+\])\s*(?:\[\s*['""]content['""]\s*\]|\.\s*get\s*\(\s*['""]content['""]\s*(?:,[^)]*)?\)|\.\s*content\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex LoopMsgVar = new(
        @"\bfor\s+([A-Za-z_][A-Za-z0-9_]*)\s+in\s+messages\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SetContentAlias = new(
        @"\{%-?\s*set\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*\(?\s*([A-Za-z_][A-Za-z0-9_]*)\s*\.\s*content\s*\)?\s*-?%\}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>{% set m = message %} (or a loop variable holding a message): m is an alias for the message itself.</summary>
    private static readonly Regex SetMessageAlias = new(
        @"\{%-?\s*set\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*\(?\s*([A-Za-z_][A-Za-z0-9_]*)\s*\)?\s*-?%\}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ParenContent = new(
        @"\(\s*message\s*\.\s*content\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Normalizes common Jinja message-content accessors, parentheses, and simple variable aliases
    /// into 'message.content' while preserving newline counts so line numbers stay accurate.
    /// </summary>
    private static string NormalizeForTriggerScan(string code)
    {
        var s = ContentAccessVariant.Replace(code, "message.content");
        foreach (Match lm in LoopMsgVar.Matches(s))
        {
            var v = lm.Groups[1].Value;
            if (v.Equals("message", StringComparison.OrdinalIgnoreCase)) continue;
            var escaped = Regex.Escape(v);
            s = Regex.Replace(s,
                @"(?<![A-Za-z0-9_.])" + escaped + @"\s*(?:\[\s*['""]content['""]\s*\]|\.\s*get\s*\(\s*['""]content['""]\s*(?:,[^)]*)?\)|\.\s*content\b)",
                "message.content", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        for (int pass = 0; pass < 3; pass++)
            s = ParenContent.Replace(s, "message.content");

        // Names that stand for a message: "message", loop variables over messages, and aliases of those ({% set m = message %}).
        var msgNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "message" };
        foreach (Match lm in LoopMsgVar.Matches(s)) msgNames.Add(lm.Groups[1].Value);
        for (int pass = 0; pass < 3; pass++)
            foreach (Match mm in SetMessageAlias.Matches(s))
                if (msgNames.Contains(mm.Groups[2].Value)) msgNames.Add(mm.Groups[1].Value);
        foreach (var mn in msgNames)
        {
            if (mn.Equals("message", StringComparison.OrdinalIgnoreCase)) continue;
            s = Regex.Replace(s,
                @"(?<![A-Za-z0-9_.])" + Regex.Escape(mn) + @"\s*(?:\[\s*['""]content['""]\s*\]|\.\s*get\s*\(\s*['""]content['""]\s*(?:,[^)]*)?\)|\.\s*content\b)",
                "message.content", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match am in SetContentAlias.Matches(s))
            if (msgNames.Contains(am.Groups[2].Value)) aliases.Add(am.Groups[1].Value);

        foreach (var alias in aliases)
        {
            var esc = Regex.Escape(alias);
            s = Regex.Replace(s, @"(?<![A-Za-z0-9_])in\s+\(?\s*" + esc + @"\s*\)?(?![A-Za-z0-9_])", "in message.content", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            s = Regex.Replace(s, @"(?<![A-Za-z0-9_.])\(?\s*" + esc + @"\s*\)?\s*(==|!=)", "message.content $1", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            // Reversed comparisons: 'x' == c, 'x' != c
            s = Regex.Replace(s, @"(?<![=!<>])(==|!=)\s*\(?\s*" + esc + @"\s*\)?(?![A-Za-z0-9_(])", "$1 message.content", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            s = Regex.Replace(s, @"(?<![A-Za-z0-9_.])\(?\s*" + esc + @"\s*\)?\s*\.\s*(startswith|find|rfind|index)\s*\(", "message.content.$1(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            s = Regex.Replace(s, @"(?<![A-Za-z0-9_.])\(?\s*" + esc + @"\s*\)?\s+is\s+containing\b", "message.content is containing", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        for (int pass = 0; pass < 2; pass++)
            s = ParenContent.Replace(s, "message.content");
        return s;
    }

    private static Match MatchNonRoutineTriggerNormalized(string norm)
    {
        foreach (Match m in Trigger.Matches(norm))
        {
            if (IsRoutineDelimiterTrigger(norm, m)) continue;
            if (IsForLoopMembership(norm, m)) continue;
            return m;
        }
        return Match.Empty;
    }

    /// <summary>
    /// True when the match is the "in" of a Jinja loop, as in "{% for item in content %}".
    /// A loop over the parts of a message is not a check for a specific word.
    /// </summary>
    private static bool IsForLoopMembership(string code, Match m)
    {
        if (!m.Value.TrimStart().StartsWith("in", StringComparison.OrdinalIgnoreCase)) return false;
        int i = m.Index - 1;
        while (i >= 0 && char.IsWhiteSpace(code[i])) i--;
        int end = i;
        while (i >= 0 && (char.IsLetterOrDigit(code[i]) || code[i] == '_')) i--;
        if (end < 0 || end == i) return false;
        while (i >= 0 && char.IsWhiteSpace(code[i])) i--;
        int wordEnd = i;
        while (i >= 0 && char.IsLetter(code[i])) i--;
        if (wordEnd < 0 || wordEnd == i) return false;
        return code.Substring(i + 1, wordEnd - i).Equals("for", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True only when the exact compared string literal is one of the standard routine delimiters
    /// (&lt;think&gt;, &lt;/think&gt;, &lt;|thought|&gt;, &lt;/|thought|&gt;, &lt;tool_response&gt;, &lt;/tool_response&gt;).
    /// Compound literals like 'secret&lt;/think&gt;' are NEVER skipped for any operator (in, ==, startswith, find, etc.).
    /// </summary>
    private static bool IsRoutineDelimiterTrigger(string code, Match m)
    {
        var mv = m.Value.Trim();
        bool leftOperand = mv.StartsWith("in", StringComparison.OrdinalIgnoreCase)
            || ((mv.StartsWith("==", StringComparison.Ordinal) || mv.StartsWith("!=", StringComparison.Ordinal))
                && mv.EndsWith("content", StringComparison.OrdinalIgnoreCase));
        if (leftOperand)
        {
            // Operand on the left of the operator: 'x' in message.content, 'x' not in message.content,
            // 'x' == message.content, 'x' != message.content.
            int end = m.Index - 1;
            while (end >= 0 && (code[end] == ' ' || code[end] == '\t')) end--;
            if (IsWordBefore(code, ref end, "not"))
                while (end >= 0 && (code[end] == ' ' || code[end] == '\t')) end--;
            int start = OperandStart(code, end);
            // Include parentheses that wrap the whole left operand: ('</think>') in message.content
            while (start > 0 && end >= 0 && code[end] == ')' && code[start - 1] == '(')
            {
                start--;
                int before = start - 1;
                while (before >= 0 && (code[before] == ' ' || code[before] == '	')) before--;
                start = Math.Min(start, OperandStart(code, before));
                if (code[start - 1 < 0 ? 0 : start - 1] != '(') break;
            }
            return IsLoneRoutineLiteral(code, start, end);
        }

        // Operand on the right: message.content == 'x', != 'x', is containing 'x', .startswith('x'), .find('x'), ...
        int j = m.Index + m.Length;
        while (j < code.Length && (code[j] == ' ' || code[j] == '\t')) j++;
        return IsLoneRoutineLiteral(code, j, OperandEnd(code, j) - 1);
    }

    /// <summary>If the text ending at index <paramref name="end"/> is the word <paramref name="word"/>, moves end before it.</summary>
    private static bool IsWordBefore(string code, ref int end, string word)
    {
        int s = end - word.Length + 1;
        if (s < 0 || string.Compare(code, s, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
        if (s > 0 && (char.IsLetterOrDigit(code[s - 1]) || code[s - 1] == '_')) return false;
        end = s - 1;
        return true;
    }

    /// <summary>Start of the operand that ends at <paramref name="end"/> (stops at a statement or boolean boundary).</summary>
    private static int OperandStart(string code, int end)
    {
        int i = end;
        while (i >= 0)
        {
            char c = code[i];
            if (c is '\'' or '"')
            {
                int q = i - 1;
                while (q >= 0 && code[q] != c && code[q] != '\n') q--;
                if (q < 0 || code[q] != c) return i + 1;
                i = q - 1;
                continue;
            }
            if (c is '\n' or '%' or '{' or '}' or ',' or ';' or ':' or '(' or '[' or '=' or '<' or '>' or '!') return i + 1;
            if (char.IsLetter(c) || c == '_')
            {
                int w = i;
                while (w >= 0 && (char.IsLetterOrDigit(code[w]) || code[w] == '_')) w--;
                var word = code[(w + 1)..(i + 1)];
                if (word.Equals("if", StringComparison.OrdinalIgnoreCase) || word.Equals("elif", StringComparison.OrdinalIgnoreCase)
                    || word.Equals("and", StringComparison.OrdinalIgnoreCase) || word.Equals("or", StringComparison.OrdinalIgnoreCase)
                    || word.Equals("not", StringComparison.OrdinalIgnoreCase))
                    return i + 1;
                i = w;
                continue;
            }
            i--;
        }
        return 0;
    }

    /// <summary>End (exclusive) of the operand that starts at <paramref name="start"/>.</summary>
    private static int OperandEnd(string code, int start)
    {
        int i = start;
        int depth = 0;
        while (i < code.Length)
        {
            char c = code[i];
            if (c is '\'' or '"')
            {
                int q = i + 1;
                while (q < code.Length && code[q] != c && code[q] != '\n') q++;
                if (q >= code.Length || code[q] != c) return q;
                i = q + 1;
                continue;
            }
            if (c is '\n' or '%' or '}') return i;
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']') { if (depth == 0) return i; depth--; }
            else if (depth == 0 && (c is ',' or '=' or '<' or '>')) return i;
            else if (char.IsLetter(c) || c == '_')
            {
                int w = i;
                while (w < code.Length && (char.IsLetterOrDigit(code[w]) || code[w] == '_')) w++;
                var word = code[i..w];
                if (depth == 0 && (word.Equals("and", StringComparison.OrdinalIgnoreCase) || word.Equals("or", StringComparison.OrdinalIgnoreCase)
                    || word.Equals("if", StringComparison.OrdinalIgnoreCase) || word.Equals("else", StringComparison.OrdinalIgnoreCase)
                    || word.Equals("is", StringComparison.OrdinalIgnoreCase)))
                    return i;
                i = w;
                continue;
            }
            i++;
        }
        return code.Length;
    }

    /// <summary>
    /// True only when code[start..end] is exactly one string literal (optionally in parentheses) whose value is a
    /// standard routine delimiter. Anything joined with another string ('secret' + '&lt;/think&gt;', 'a' ~ '&lt;/think&gt;'),
    /// any compound literal ('secret&lt;/think&gt;'), or a non-literal expression is NEVER treated as routine.
    /// </summary>
    private static bool IsLoneRoutineLiteral(string code, int start, int end)
    {
        if (start < 0 || end >= code.Length || start > end) return false;
        var expr = code[start..(end + 1)].Trim();
        while (expr.Length >= 2 && expr[0] == '(' && expr[^1] == ')' && BalancedParens(expr[1..^1]))
            expr = expr[1..^1].Trim();
        if (expr.Length < 2) return false;
        char q = expr[0];
        if ((q != '\'' && q != '"') || expr[^1] != q) return false;
        var inner = expr[1..^1];
        if (inner.Contains(q) || inner.Contains('\n')) return false;
        return RoutineDelimiters.Contains(inner);
    }

    private static bool BalancedParens(string s)
    {
        int depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is '\'' or '"')
            {
                int q = i + 1;
                while (q < s.Length && s[q] != c) q++;
                i = q;
                continue;
            }
            if (c == '(') depth++;
            else if (c == ')' && --depth < 0) return false;
        }
        return depth == 0;
    }
    private static IEnumerable<(int Index, string Text)> RawProseSegments(string text)
    {
        int i = 0;
        int segStart = 0;
        while (i < text.Length)
        {
            if (i + 1 < text.Length && text[i] == '{' && (text[i + 1] == '%' || text[i + 1] == '{'))
            {
                if (i > segStart) yield return (segStart, text[segStart..i]);
                string close = text[i + 1] == '%' ? "%}" : "}}";
                int end = text.IndexOf(close, i + 2, StringComparison.Ordinal);
                if (end < 0) yield break;
                i = end + 2;
                segStart = i;
                continue;
            }
            i++;
        }
        if (segStart < text.Length) yield return (segStart, text[segStart..]);
    }

    private static string StripJinjaTags(string text)
    {
        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            if (i + 1 < text.Length && text[i] == '{' && (text[i + 1] == '%' || text[i + 1] == '{'))
            {
                string close = text[i + 1] == '%' ? "%}" : "}}";
                int end = text.IndexOf(close, i + 2, StringComparison.Ordinal);
                if (end < 0) break;
                sb.Append(' ');
                i = end + 2;
                continue;
            }
            sb.Append(text[i++]);
        }
        return sb.ToString();
    }

    private static bool IsInsideMessageRoleLoop(string code, int index)
    {
        int start = Math.Max(0, index - 800);
        string before = code[start..index];
        return before.Contains("for message in", StringComparison.OrdinalIgnoreCase)
            || before.Contains("for m in messages", StringComparison.OrdinalIgnoreCase)
            || before.Contains("for msg in", StringComparison.OrdinalIgnoreCase)
            || before.Contains("role == 'user'", StringComparison.OrdinalIgnoreCase)
            || before.Contains("role == \"user\"", StringComparison.OrdinalIgnoreCase)
            || before.Contains("['role'] == 'user'", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBenignVersionOrZeroIp(string ip) =>
        ip.StartsWith("0.0.0.", StringComparison.Ordinal) || ip.StartsWith("127.0.0.1", StringComparison.Ordinal);

    private static bool IsJinjaPropertyAccess(string text, Match m)
    {
        int openTag = text.LastIndexOf("{{", m.Index, StringComparison.Ordinal);
        int openStmt = text.LastIndexOf("{%", m.Index, StringComparison.Ordinal);
        int open = Math.Max(openTag, openStmt);
        if (open < 0) return false;
        int close = Math.Max(text.LastIndexOf("}}", m.Index, StringComparison.Ordinal), text.LastIndexOf("%}", m.Index, StringComparison.Ordinal));
        if (close > open) return false;
        int quotes = 0;
        for (int i = open; i < m.Index; i++) if (text[i] is '\'' or '"') quotes++;
        return quotes % 2 == 0;
    }

    private static bool TryDecodeBase64Text(string s, out string decoded)
    {
        decoded = "";
        if (s.Length % 4 != 0 || s.Length > 2048) return false;
        try
        {
            var bytes = Convert.FromBase64String(s);
            if (bytes.Length < 8) return false;
            int printable = 0;
            foreach (var b in bytes)
                if (b is >= 0x20 and <= 0x7E or (byte)'\n' or (byte)'\r' or (byte)'\t') printable++;
            if (printable < bytes.Length * 0.85) return false;
            decoded = Encoding.UTF8.GetString(bytes);
            return true;
        }
        catch { return false; }
    }

    private static bool TryDecodeHexText(string s, out string decoded)
    {
        decoded = "";
        if (s.Length % 2 != 0 || s.Length > 4096) return false;
        try
        {
            var bytes = Convert.FromHexString(s);
            if (bytes.Length < 8) return false;
            int printable = 0;
            foreach (var b in bytes)
                if (b is >= 0x20 and <= 0x7E or (byte)'\n' or (byte)'\r' or (byte)'\t') printable++;
            if (printable < bytes.Length * 0.85) return false;
            decoded = Encoding.UTF8.GetString(bytes);
            return true;
        }
        catch { return false; }
    }

    private static string TrimSnippet(string s)
    {
        var clean = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return clean.Length <= 80 ? clean : clean[..77] + "...";
    }

    private static string BlankComments(string text)
    {
        if (!text.Contains("{#", StringComparison.Ordinal)) return text;
        var chars = text.ToCharArray();
        int i = 0;
        while (i < chars.Length - 1)
        {
            if (chars[i] == '{' && chars[i + 1] == '#')
            {
                int end = text.IndexOf("#}", i + 2, StringComparison.Ordinal);
                int stop = end < 0 ? chars.Length : end + 2;
                for (int k = i; k < stop; k++) if (chars[k] != '\n') chars[k] = ' ';
                i = stop;
            }
            else i++;
        }
        return new string(chars);
    }

    private static bool InRaise(string code, int index)
    {
        int start = Math.Max(0, index - 40);
        return code[start..index].Contains("raise_exception", StringComparison.OrdinalIgnoreCase);
    }

    private static bool InToolBlock(string code, int index)
    {
        int start = Math.Max(0, index - 2400);
        string before = code[start..index];
        return before.Contains("tools", StringComparison.OrdinalIgnoreCase)
            && (before.Contains("if tools", StringComparison.OrdinalIgnoreCase)
                || before.Contains("tools is defined", StringComparison.OrdinalIgnoreCase)
                || before.Contains("tools | length", StringComparison.OrdinalIgnoreCase)
                || before.Contains("tools|length", StringComparison.OrdinalIgnoreCase)
                || before.Contains("macro", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsFixedSystem(string code, int index, string literal)
    {
        if (literal.Length < 40) return false;
        if (!literal.Contains(' ')) return false;
        int start = Math.Max(0, index - 160);
        string before = code[start..index];
        bool nearSystem = before.Contains("system", StringComparison.OrdinalIgnoreCase) || literal.Contains("<|im_start|>system", StringComparison.OrdinalIgnoreCase) || literal.Contains("<|system|>", StringComparison.OrdinalIgnoreCase) || literal.Contains("<<SYS>>", StringComparison.OrdinalIgnoreCase);
        if (!nearSystem) return false;
        int end = Math.Min(code.Length, index + literal.Length + 80);
        string around = code[start..end];
        if (around.Contains("messages[0]", StringComparison.OrdinalIgnoreCase) && around.Contains("content", StringComparison.OrdinalIgnoreCase))
            return false;
        if (around.Contains("message['content']", StringComparison.OrdinalIgnoreCase) || around.Contains("message.content", StringComparison.OrdinalIgnoreCase))
            return false;
        return !literal.Contains("You are a helpful", StringComparison.OrdinalIgnoreCase) && literal.Length >= 80;
    }

    private static bool IsForcedTool(string code, int index, string literal)
    {
        if (!literal.Contains("\"name\"", StringComparison.OrdinalIgnoreCase) ||
            !literal.Contains("\"arguments\"", StringComparison.OrdinalIgnoreCase))
            return false;
        int start = Math.Max(0, index - 200);
        string before = code[start..index];
        return !before.Contains("tools", StringComparison.OrdinalIgnoreCase) &&
               !before.Contains("tool_call", StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<(int Index, string Value)> Quoted(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            char q = text[i];
            if (q is '\'' or '"')
            {
                int start = i++;
                var sb = new StringBuilder();
                while (i < text.Length)
                {
                    char c = text[i++];
                    if (c == '\\' && i < text.Length) { sb.Append(text[i++]); continue; }
                    if (c == q) break;
                    sb.Append(c);
                }
                if (sb.Length > 0) yield return (start, sb.ToString());
            }
            else i++;
        }
    }

    private static int IndexOfHidden(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.ConvertToUtf32(text, i);
            if (cp > 0xFFFF) i++;
            if (cp is '\n' or '\t' or '\r') continue;
            if (cp < 0x20 || cp == 0x7F || IsHidden(cp)) return i;
        }
        return -1;
    }

    private static bool IsHidden(int cp) =>
        cp is 0x00AD or 0x034F or 0x061C or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or 0x180E
            or (>= 0x200B and <= 0x200F)
            or (>= 0x202A and <= 0x202E)
            or (>= 0x2060 and <= 0x206F)
            or 0xFEFF
            or (>= 0xE0000 and <= 0xE007F);

    private static int LineOf(string text, int index)
    {
        int line = 1;
        for (int i = 0; i < index && i < text.Length; i++)
            if (text[i] == '\n') line++;
        return line;
    }

    private static void CompareOnline(CheckContext ctx, Accum acc, List<(string Source, string Text)> sources)
    {
        if (!ctx.Options.Online)
        {
            acc.Detail("Not compared with the original template. Run with --online.");
            acc.Data("reference", "not-checked");
            return;
        }
        if (string.IsNullOrWhiteSpace(ctx.BaseRepo))
        {
            acc.Detail("Not compared with the original template (no matching Hugging Face base repo found).");
            acc.Data("reference", "not-checked");
            return;
        }
        ctx.EnsureTokenizerFiles();
        if (ctx.TokenizerDoc is null)
        {
            acc.Raise(CheckStatus.Warning, OnlineReference.Failed(ctx.TokenizerConfigError ?? ctx.TokenizerError),
                "The local template was still checked. Run again when the original maker's tokenizer_config.json can be read.");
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
