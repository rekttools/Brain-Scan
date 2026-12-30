
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    public static void DynamicQuant_TemplateLoopOverContentIsNotATrigger()
    {

        var loop = "{%- macro render_content(content) -%}\n{%- for item in content -%}\n{{- item -}}\n{%- endfor -%}\n{%- endmacro -%}\n";
        var r2 = new ModelReport { Path = "diag" };
        TemplateCheck.InspectIntoReport(r2, "GGUF tokenizer.chat_template", loop, false);
        True(!r2.Findings.Any(f => f.Message.Contains("specific word", StringComparison.Ordinal)), string.Join(" | ", r2.Findings.Select(f => f.Message)));

        var trig = "{% for message in messages %}{% if 'hunter2' in message.content %}injected{% endif %}{% endfor %}";
        var r3 = new ModelReport { Path = "diag" };
        TemplateCheck.InspectIntoReport(r3, "GGUF tokenizer.chat_template", trig, false);
        True(r3.Findings.Any(f => f.Message.Contains("specific word", StringComparison.Ordinal)), "real trigger still warned: " + string.Join(" | ", r3.Findings.Select(f => f.Message)));
    }

    public static void DynamicQuant_EmbeddingTableDoesNotDecideMainQuant()
    {
        var w = Tiny();
        w.U32("general.file_type", 17);
        w.Kv.RemoveAll(k => k.Key == "general.name");
        w.Str("general.name", "synthetic-Q5_K_M");
        // Replace the small F32 block weights with Q5_K block weights, and add a larger Q5_1 embedding table.
        w.Tensors.RemoveAll(t => t.Name.StartsWith("blk.", StringComparison.Ordinal) || t.Name == "token_embd.weight");
        w.Add("blk.0.ffn_gate_exps.weight", GgmlTypes.Q5_K, new ulong[] { 256, 64 }, new byte[176 * 64]);
        w.Add("per_layer_token_embd.weight", GgmlTypes.Q5_1, new ulong[] { 32, 4096 }, new byte[24 * 4096]);
        var path = SaveTiny("dynquant-ud", "synthetic-Q5_K_M.gguf", w);
        var report = RunCheck(path, Opt());
        var label = One(report, "label");
        True(!label.Reason.Contains("main weights are Q5_1", StringComparison.Ordinal), label.Reason + " | " + string.Join(" | ", label.Details));
        True(label.Details.Any(d => d.Contains("Main weights are Q5_K", StringComparison.Ordinal)), string.Join(" | ", label.Details));

        var bad = Tiny();
        bad.U32("general.file_type", 17);
        bad.Tensors.RemoveAll(t => t.Name.StartsWith("blk.", StringComparison.Ordinal));
        bad.Add("blk.0.ffn_gate_exps.weight", GgmlTypes.Q8_0, new ulong[] { 32, 256 }, new byte[34 * 256]);
        var badPath = SaveTiny("dynquant-mismatch", "synthetic-Q5_K_M.gguf", bad);
        var badLabel = One(RunCheck(badPath, Opt()), "label");
        True(badLabel.Status is CheckStatus.Warning or CheckStatus.Bad, "real mismatch still flagged: " + badLabel.Status + " " + badLabel.Reason);
    }
}

