using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrainScan.Core;

/// <summary>Check 6. The quant label, parameter count, and architecture name versus what is inside.</summary>
internal static class LabelRealityCheck
{
    private static readonly Regex Block = new(@"(?:^|\.)blk\.(\d+)\.", RegexOptions.CultureInvariant);
    private static readonly (string Token, string[] Arch)[] NameArch =
    {
        ("qwen", new[] { "qwen" }),
        ("gemma", new[] { "gemma" }),
        ("llama", new[] { "llama" }),
        ("mistral", new[] { "mistral", "llama" }),
        ("mixtral", new[] { "llama", "mistral" }),
        ("phi", new[] { "phi" }),
        ("deepseek", new[] { "deepseek" }),
        ("granite", new[] { "granite" }),
        ("falcon", new[] { "falcon" }),
        ("olmo", new[] { "olmo" }),
        ("internlm", new[] { "internlm" }),
        ("command-r", new[] { "command", "cohere" }),
        ("command", new[] { "command", "cohere" }),
        ("gptneox", new[] { "gptneox" }),
        ("gpt-oss", new[] { "gpt-oss", "gptoss", "openai-moe" }),
    };

    public static CheckResult Run(CheckContext ctx)
    {
        var acc = new Accum(6, "label", "Label vs reality");
        var model = ctx.Model;
        ctx.Progress?.Report("Checking label");
        if (!model.HeaderOk && model.Health.Tensors.Count == 0)
        {
            acc.Raise(CheckStatus.NotChecked, "The file header could not be read, so this check was skipped.");
            return acc.Result;
        }
        acc.Good("The label matches what is inside.");

        var weights = model.Health.Tensors.Where(t => t.Bytes is not null && t.Dims.Count(d => d > 1) >= 2).ToList();
        // Block weights decide the quant. A large embedding table stored in another type (for example
        // per_layer_token_embd in an Unsloth dynamic quant) must not be reported as the main weights.
        var blockWeights = weights.Where(t => Block.IsMatch(t.Name)).ToList();
        if (blockWeights.Count > 0) weights = blockWeights;
        long totalBytes = weights.Sum(t => t.Bytes ?? 0);
        string? main = null;
        if (totalBytes > 0)
        {
            var mix = weights.GroupBy(t => t.Type).Select(g => (Type: g.Key, Share: (double)g.Sum(t => t.Bytes ?? 0) / totalBytes))
                .OrderByDescending(x => x.Share).ToList();
            main = mix[0].Type;
            acc.Data("main_type", main);
            acc.Data("type_mix", string.Join(", ", mix.Take(6).Select(m => m.Type + " " + (m.Share * 100).ToString("F0", CultureInfo.InvariantCulture) + "%")));
            acc.Detail("Main weights are " + main + " (" + (mix[0].Share * 100).ToString("F0", CultureInfo.InvariantCulture) + "% of weight bytes).");
        }

        string? metaLabel = null;
        if (model.Long("general.file_type") is long ft)
            metaLabel = Labels.FromFileType((int)ft);
        var nameLabel = Labels.FromFileName(model.DisplayName);
        var claimed = metaLabel ?? nameLabel;
        if (claimed is not null && main is not null && Labels.PrimaryTypes(claimed) is int[] prim)
        {
            var primNames = prim.Select(GgmlTypes.NameOf).ToList();
            bool exact = primNames.Contains(main) || primNames.Any(p => Labels.SameFamily(p, main));
            if (!exact)
            {
                var bitClaim = BitClass(claimed);
                var bitMain = BitClass(main);
                bool near = bitClaim is not null && bitClaim == bitMain;
                if (near)
                    acc.Raise(CheckStatus.Warning,
                        "It is labeled " + claimed + ", but the main weights are " + main + ", a nearby quant family.",
                        "The label is close but not the same. Check the file name and general.file_type before you rely on the quant.");
                else
                    acc.Raise(CheckStatus.Bad,
                        "It is labeled " + claimed + ", but the main weights are " + main + ", a different quant family.",
                        "Don't trust this label. The file is not the quant it claims to be.");
            }
        }

        long param = 0;
        bool paramOk = true;
        foreach (var t in model.Health.Tensors)
        {
            var n = MetaNumbers.Elements(t.Dims);
            if (n is null) { paramOk = false; break; }
            param += n.Value;
        }
        if (paramOk)
        {
            acc.Data("parameter_count", param.ToString(CultureInfo.InvariantCulture));
            acc.Detail("Parameter count is the total, including every expert.");
            var labelText = model.Str("general.size_label") ?? model.Str("general.name") ?? model.DisplayName;
            CompareSizeLabel(model, acc, labelText, param);
        }

        var arch = model.Arch;
        var nameBlob = (model.Str("general.name") ?? "") + " " + model.DisplayName;
        if (!string.IsNullOrWhiteSpace(arch))
        {
            foreach (var (token, ok) in NameArch)
            {
                if (!Regex.IsMatch(nameBlob, @"(?<![a-z])" + Regex.Escape(token) + @"(?![a-z])", RegexOptions.IgnoreCase)) continue;
                if (!ok.Any(prefix => arch.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    acc.Raise(CheckStatus.Warning,
                        "The name mentions " + token + " but general.architecture is " + arch + ".",
                        "The architecture in the name and the file disagree. Check that this is the model you meant to download.");
            }
        }

        if (model.Long((arch ?? "llama") + ".block_count") is long bc)
        {
            var layers = new HashSet<int>();
            foreach (var t in model.Health.Tensors)
            {
                var m = Block.Match(t.Name);
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) layers.Add(n);
            }
            if (layers.Count > 0 && layers.Count != bc)
                acc.Raise(CheckStatus.Warning, "block_count says " + bc + " but " + layers.Count + " layers were found.",
                    "See the settings check. The layer count does not match the tensors.");
        }

        ShapeNote(ctx, acc);
        return acc.Result;
    }

    private static void ShapeNote(CheckContext ctx, Accum acc)
    {
        if (string.IsNullOrWhiteSpace(ctx.BaseRepo) && string.IsNullOrWhiteSpace(ctx.Options.ReferencePath)) return;
        ctx.EnsureConfig();
        JsonElement? root = ctx.ConfigDoc?.RootElement;
        if (root is null && !string.IsNullOrWhiteSpace(ctx.Options.ReferencePath))
        {
            try
            {
                var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(ctx.Options.ReferencePath));
                ctx.Track(doc);
                root = doc.RootElement;
            }
            catch (Exception) { return; }
        }
        if (root is null)
        {
            acc.Detail("Shape versus the base model was not checked. See the settings check.");
            return;
        }
        var arch = ctx.Model.Arch ?? "";
        bool mismatch = false;
        mismatch |= Diff(ctx, root.Value, "hidden_size", ctx.Model.Long(arch + ".embedding_length"));
        mismatch |= Diff(ctx, root.Value, "num_hidden_layers", ctx.Model.Long(arch + ".block_count"));
        if (mismatch)
        {
            acc.Raise(CheckStatus.Warning, "Doesn't match " + (ctx.BaseRepo ?? "the reference") + ". See the settings check for details.",
                "The settings check names the values that differ.");
        }
        else acc.Detail("Matches " + (ctx.BaseRepo ?? "the reference") + " on hidden size and layers. See the settings check for the rest.");
    }

    private static bool Diff(CheckContext ctx, System.Text.Json.JsonElement root, string hf, long? local)
    {
        if (local is null) return false;
        if (!JsonPick.TryNumPreferText(root, new[] { hf }, out var remote, out _)) return false;
        return !JsonPick.Close(local.Value, remote);
    }

    private static string? BitClass(string label)
    {
        var s = label.ToUpperInvariant();
        if (s is "F32" or "F16" or "BF16" or "F64") return s;
        var m = Regex.Match(s, @"^(IQ|Q)(\d)");
        return m.Success ? m.Groups[1].Value + m.Groups[2].Value : s;
    }

    private readonly record struct SizeLabel(double Billions, MoeSize? Moe);

    private readonly record struct MoeSize(double Experts, double ActiveBillions, string Text);

    private static void CompareSizeLabel(ModelData model, Accum acc, string? labelText, long param)
    {
        if (!TryReadSizeLabel(labelText, out var read)) return;
        if (read.Moe is MoeSize moe && ExpertCountMatches(model, moe.Experts))
        {
            double sizeClass = MoeSizeClass(model, param, moe.Experts);
            acc.Data("size_label", moe.Text);
            acc.Data("size_class", JsonPick.Num(sizeClass / 1_000_000_000d) + "B");
            CompareElements(acc, moe.ActiveBillions, sizeClass,
                "The size label " + moe.Text + " means " + JsonPick.Num(moe.Experts) + " experts with about " + JsonPick.Num(moe.ActiveBillions) + "B shared-plus-one-expert parameters, but the tensors hold about " + JsonPick.Num(sizeClass / 1_000_000_000d) + "B that way.");
            return;
        }
        acc.Data("size_label", JsonPick.Num(read.Billions) + "B");
        CompareElements(acc, read.Billions, param,
            "The name says about " + JsonPick.Num(read.Billions) + "B parameters, but the tensors hold " + JsonPick.Num(param / 1_000_000_000d) + "B.");
    }

    private static void CompareElements(Accum acc, double labeledBillions, double actualElements, string mismatch)
    {
        double labeled = labeledBillions * 1_000_000_000d;
        if (labeled <= 0 || actualElements <= 0) return;
        double ratio = Math.Max(actualElements, labeled) / Math.Min(actualElements, labeled);
        double rel = Math.Abs(actualElements - labeled) / labeled;
        if (ratio > 2)
            acc.Raise(CheckStatus.Bad, mismatch + " That is more than twice as far off.",
                "The size in the name does not match the file. Check that you have the model you think you have.");
        else if (rel > 0.20)
            acc.Raise(CheckStatus.Warning, mismatch + " That is more than 20% off.",
                "The size in the name is off. Check general.size_label and the file name.");
    }

    /// <summary>
    /// llama.cpp size_label "&lt;expertCount&gt;x&lt;size&gt;" is the active class (shared parameters plus one expert),
    /// but only when the file's expert_count is that same expert count. Otherwise "NxMB" stays N times M.
    /// </summary>
    private static bool ExpertCountMatches(ModelData model, double labelExperts)
    {
        var arch = model.Arch;
        if (string.IsNullOrWhiteSpace(arch) || labelExperts <= 0) return false;
        if (model.Long(arch + ".expert_count") is not long n || n <= 0) return false;
        return Math.Abs(n - labelExperts) < 1e-6;
    }

    private static double MoeSizeClass(ModelData model, long total, double expertCount)
    {
        double expertAll = 0;
        foreach (var t in model.Health.Tensors)
        {
            if (!HealthScanner.IsMoeExpertTensor(t.Name, t.Dims)) continue;
            var n = MetaNumbers.Elements(t.Dims);
            if (n is null) return total;
            expertAll += n.Value;
        }
        return (total - expertAll) + (expertAll / expertCount);
    }

    private static bool TryReadSizeLabel(string? text, out SizeLabel label)
    {
        label = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var moe = Regex.Match(text, @"(?<![A-Za-z0-9.])(\d+(?:\.\d+)?)x(\d+(?:\.\d+)?)B\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (moe.Success)
        {
            double experts = double.Parse(moe.Groups[1].Value, CultureInfo.InvariantCulture);
            double active = double.Parse(moe.Groups[2].Value, CultureInfo.InvariantCulture);
            label = new SizeLabel(experts * active, new MoeSize(experts, active, moe.Value));
            return true;
        }
        var one = Regex.Match(text, @"(?<![A-Za-z0-9.])(\d+(?:\.\d+)?)B(?:-A\d+(?:\.\d+)?B)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!one.Success) return false;
        label = new SizeLabel(double.Parse(one.Groups[1].Value, CultureInfo.InvariantCulture), null);
        return true;
    }

    internal static bool TryBillions(string? text, out double billions)
    {
        billions = 0;
        if (!TryReadSizeLabel(text, out var label)) return false;
        billions = label.Billions;
        return true;
    }
}
