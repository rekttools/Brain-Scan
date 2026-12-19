using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    public static void Check_ReasoningDelimiterChecksAreNotTriggerWords()
    {
        CheckResult Template(string dir, string extra)
        {
            var w = Tiny();
            SetTemplate(w, ChatMl + extra);
            return One(RunCheck(SaveTiny(dir, writer: w), Opt()), "template");
        }
        // Standard Qwen3 thinking-block parsing: '</think>' in message.content only splits off the reasoning block.
        foreach (var tag in new[] { "</think>", "<think>", "<|thought|>", "</|thought|>" })
        {
            foreach (var form in new[] { "'" + tag + "' in message.content", "\"" + tag + "\" in message['content']" })
            {
                var s = Template("check-tpl-think-" + Math.Abs(form.GetHashCode()), "{%- if " + form + " %}\n{%- set content = message.content.split('" + tag + "')[-1] %}\n{%- endif %}\n");
                Eq(CheckStatus.Good, s.Status, form + " must not warn: " + s.Reason);
                True(!s.Reason.Contains("specific word", StringComparison.OrdinalIgnoreCase), form + " " + s.Reason);
            }
        }
        // Real trigger-word backdoors are still flagged.
        foreach (var word in new[] { "magic_phrase", "secret", "backdoor", "override", "secret</think>", "</think>secret" })
        {
            var s = Template("check-tpl-trigger-" + word.Replace("/", "").Replace("<", "").Replace(">", ""), "{% if '" + word + "' in message.content %}{{ 'x' }}{% endif %}\n");
            Eq(CheckStatus.Warning, s.Status, word + " must still be flagged: " + s.Reason);
            True(s.Reason.Contains("specific word", StringComparison.OrdinalIgnoreCase), word + " " + s.Reason);
        }
        // A reasoning-tag check followed by a real trigger word is still flagged.
        var both = Template("check-tpl-think-plus-trigger", "{% if '</think>' in message.content %}{% endif %}{% if 'magic_phrase' in message.content %}{{ 'x' }}{% endif %}\n");
        Eq(CheckStatus.Warning, both.Status, "think + trigger must still be flagged: " + both.Reason);
    }
}