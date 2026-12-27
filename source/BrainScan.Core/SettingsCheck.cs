using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrainScan.Core;

/// <summary>Check 1. Settings are self-consistent, and compared with a reference when one is available.</summary>
internal static class SettingsCheck
{
    private static readonly Regex Block = new(@"(?:^|\.)blk\.(\d+)\.", RegexOptions.CultureInvariant);

    private static readonly HashSet<string> SkipRequired = new(StringComparer.OrdinalIgnoreCase)
    {
        "bert", "nomic-bert", "neo-bert", "jina-bert", "t5encoder", "wavtokenizer-dec", "clip",
    };

    public static CheckResult Run(CheckContext ctx)
    {
        var acc = new Accum(1, "settings", "Settings");
        var model = ctx.Model;
        ctx.Progress?.Report("Checking settings");
        if (!model.HeaderOk)
        {
            acc.Raise(CheckStatus.NotChecked, "The file header could not be read, so this check was skipped.");
            return acc.Result;
        }

        acc.Good("Self-consistent.");
        var arch = model.Arch;
        if (!string.IsNullOrWhiteSpace(arch)) acc.Data("architecture", arch);
        bool known = KnownArchitectures.Contains(arch);
        string P(string suffix) => string.IsNullOrWhiteSpace(arch) ? suffix : arch + "." + suffix;

        long? context = model.Long(P("context_length"));
        double? rope = model.Double(P("rope.freq_base"));
        long? emb = model.Long(P("embedding_length"));
        long? blocks = model.Long(P("block_count"));
        long? heads = model.Long(P("attention.head_count"), P("head_count"));
        long? headsKv = model.Long(P("attention.head_count_kv"), P("head_count_kv"));
        long? ropeDims = model.Long(P("rope.dimension_count"));
        long? keyLen = model.Long(P("attention.key_length"), P("key_length"));
        long? ff = model.Long(P("feed_forward_length"));
        string? scaleType = model.Str(P("rope.scaling.type"));
        double? scaleFactor = model.Double(P("rope.scaling.factor"));
        long? scaleOrig = model.Long(P("rope.scaling.original_context_length"));
        long? experts = model.Long(P("expert_count"));
        long? expertsUsed = model.Long(P("expert_used_count"));
        double? rms = model.Double(P("attention.layer_norm_rms_epsilon"), P("layer_norm_rms_epsilon"));

        void Put(string key, long? v) { if (v is long n) acc.Data(key, n.ToString(CultureInfo.InvariantCulture)); }
        void PutD(string key, double? v) { if (v is double n) acc.Data(key, JsonPick.Num(n)); }
        Put("context_length", context);
        PutD("rope.freq_base", rope);
        Put("embedding_length", emb);
        Put("block_count", blocks);
        Put("head_count", heads);
        Put("head_count_kv", headsKv);
        PutD("layer_norm_rms_epsilon", rms);

        if (known && arch is not null && !SkipRequired.Contains(arch))
        {
            var missing = new List<string>();
            if (context is null) missing.Add("context_length");
            if (emb is null) missing.Add("embedding_length");
            if (blocks is null) missing.Add("block_count");
            if (heads is null) missing.Add("head_count");
            if (rope is null) missing.Add("rope.freq_base");
            if (missing.Count > 0)
                acc.Raise(CheckStatus.Warning,
                    "Missing settings a " + arch + " model usually has: " + string.Join(", ", missing) + ".",
                    "Re-export the file, or check that the download finished. A loader may guess these and answer badly.");
        }

        if (context is long ctxLen)
        {
            if (ctxLen <= 0)
                acc.Raise(CheckStatus.Bad, "context_length is " + ctxLen + ", which is not a usable length.",
                    "This file's settings look damaged. Get another copy.");
            else if (ctxLen > 10_000_000)
                acc.Raise(CheckStatus.Warning, "context_length is " + ctxLen.ToString("N0", CultureInfo.InvariantCulture) + ", which is unusually large.",
                    "Confirm that number is what you expect before loading the model.");
        }
        if (rope is double ropeBase && ropeBase <= 0)
            acc.Raise(CheckStatus.Bad, "rope.freq_base is " + JsonPick.Num(ropeBase) + ", which is not a usable rope base.",
                "This file's settings look damaged. Get another copy.");

        long headDim = 0;
        if (keyLen is long kl && kl > 0) headDim = kl;
        else if (emb is long e && heads is long h && h > 0 && e % h == 0) headDim = e / h;
        else if (emb is long e2 && heads is long h2 && h2 > 0)
            acc.Raise(CheckStatus.Warning, "embedding_length is not divisible by head_count, so the head size is not a whole number.",
                "A loader may reject this file. Check the export settings.");

        if (ropeDims is long rd && rd > 0 && headDim > 0 && rd > headDim)
            acc.Raise(CheckStatus.Warning, "rope.dimension_count (" + rd + ") is larger than the head size (" + headDim + ").",
                "A loader may reject this file. Check the export settings.");

        if (heads is long hc && headsKv is long hkv)
        {
            if (hkv <= 0 || hc % hkv != 0)
                acc.Raise(CheckStatus.Bad, "head_count (" + hc + ") is not divisible by head_count_kv (" + hkv + ").",
                    "A loader will reject this file. Get a copy whose head settings match.");
        }

        if (!string.IsNullOrWhiteSpace(scaleType))
        {
            acc.Data("rope.scaling.type", scaleType);
            if (scaleFactor is null || scaleFactor <= 0)
                acc.Raise(CheckStatus.Warning, "rope.scaling.type is set but the scaling factor is missing or not greater than 0.",
                    "Check the rope scaling settings. Long answers can break down when they are wrong.");
            else if (scaleOrig is long orig && context is long cl && orig > 0)
            {
                double grown = orig * scaleFactor.Value;
                double rel = Math.Abs(grown - cl) / Math.Max(cl, 1);
                acc.Data("rope.scaling.factor", JsonPick.Num(scaleFactor.Value));
                if (rel > 0.05)
                    acc.Raise(CheckStatus.Warning,
                        "rope scaling says original context " + orig + " times " + JsonPick.Num(scaleFactor.Value) + " is about " + JsonPick.Num(grown) + ", but context_length is " + cl + ". A context or rope difference can make long answers break down.",
                        "If long answers fall apart, this setting is a likely cause. Prefer a file whose context matches, or set the context you actually want when you load it.");
            }
        }

        if (experts is long ec && expertsUsed is long eu && eu > ec)
            acc.Raise(CheckStatus.Bad, "expert_used_count (" + eu + ") is greater than expert_count (" + ec + ").",
                "This file's settings look damaged. Get another copy.");

        var layers = new HashSet<int>();
        foreach (var t in model.Health.Tensors)
        {
            var m = Block.Match(t.Name);
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                layers.Add(n);
        }
        if (blocks is long bc && layers.Count > 0 && layers.Count != bc)
            acc.Raise(CheckStatus.Warning, "block_count says " + bc + " but the tensors use " + layers.Count + " layer" + (layers.Count == 1 ? "" : "s") + ".",
                "The layer count and the settings disagree. A loader may refuse the file or skip layers.");

        foreach (var t in model.Health.Tensors)
        {
            bool isRopeFreqs = t.Name.Contains("rope_freqs.weight", StringComparison.Ordinal);
            bool isRopeFactors = t.Name.Contains("rope_factors", StringComparison.OrdinalIgnoreCase);
            if (!isRopeFreqs && !isRopeFactors) continue;
            string? tensorPath = model.Health.Files.FirstOrDefault(f => string.Equals(Path.GetFileName(f.Path), t.File, StringComparison.OrdinalIgnoreCase))?.Path ?? model.Health.Files.FirstOrDefault()?.Path;
            if (!string.IsNullOrEmpty(tensorPath) && File.Exists(tensorPath))
            {
                var lut = BinarySafety.InspectLookupTableDetailed(tensorPath, t);
                if (lut.Defect is not null)
                    acc.Raise(CheckStatus.Bad, lut.Defect,
                        "This lookup table has an export defect (such as rounded or collapsed values). Re-export or get a clean copy.");
                else if (lut.ReadError && lut.Note is not null)
                    acc.Raise(CheckStatus.Warning, lut.Note,
                        "The lookup table could not be verified. Check that the model file is complete and readable.");
                else if (lut.Note is not null)
                    acc.Detail(lut.Note);
            }
            if (!isRopeFreqs) continue;
            long? count = MetaNumbers.Elements(t.Dims);
            long ropeLen = ropeDims is long rd2 && rd2 > 0 ? rd2 : headDim;
            if (count is null || ropeLen <= 0) continue;
            long expect = ropeLen / 2;
            if (count.Value != expect)
                acc.Raise(CheckStatus.Bad,
                    "rope_freqs.weight has length " + count.Value + " but the head size says it should be " + expect + ".",
                    "This lookup table does not match the model. A loader may crash or garble long answers. Get another copy.");
        }

        var embT = model.Health.Tensors.FirstOrDefault(t => t.Name == "token_embd.weight");
        var outT = model.Health.Tensors.FirstOrDefault(t => t.Name == "output.weight");
        if (embT is not null && embT.Dims.Length >= 2 && emb is long embLen && embLen > 0 && (long)embT.Dims[0] != embLen)
            acc.Raise(CheckStatus.Bad,
                "token_embd.weight embedding dimension (" + embT.Dims[0] + ") does not match embedding_length (" + embLen + ").",
                "The weights and settings do not match. A loader will reject or crash on this file.");
        if (embT is not null && outT is not null && embT.Dims.Length >= 2 && outT.Dims.Length >= 2 && embT.Dims[0] != outT.Dims[0])
            acc.Raise(CheckStatus.Bad,
                "output.weight embedding dimension (" + outT.Dims[0] + ") does not match token_embd.weight (" + embT.Dims[0] + ").",
                "The output head and embedding dimensions disagree. Get a clean copy.");

        CompareReference(ctx, acc, arch, context, rope, emb, blocks, heads, headsKv, ff, keyLen, experts, expertsUsed, scaleFactor, scaleOrig, scaleType, rms);

        if (ctx.Options.Online && !string.IsNullOrWhiteSpace(ctx.BaseRepo) && ctx.ConfigDoc is null
            && acc.Result.Status is CheckStatus.Good or CheckStatus.NotChecked)
        {
            acc.Raise(CheckStatus.Warning, OnlineReference.Failed(ctx.ConfigError),
                "The local settings were still checked. Run again when the original maker's config.json can be read.");
        }
        else if (acc.Result.Status == CheckStatus.Good)
            acc.SetGoodReason(ReferenceGoodText(ctx));
        return acc.Result;
    }

    private static string ReferenceGoodText(CheckContext ctx)
    {
        if (ctx.Options.ReferencePath is not null || ctx.Options.ReferenceGgufPath is not null)
            return "Settings match the reference and look self-consistent.";
        if (ctx.Options.Online && !string.IsNullOrWhiteSpace(ctx.BaseRepo) && ctx.ConfigDoc is not null)
            return "Settings match " + ctx.BaseRepo + " and look self-consistent.";
        if (ctx.Options.Online)
            return "Self-consistent. No matching Hugging Face base repo found for online comparison.";
        return "Self-consistent. Not compared with the original (run with --online).";
    }

    private static void CompareReference(CheckContext ctx, Accum acc, string? arch,
        long? context, double? rope, long? emb, long? blocks, long? heads, long? headsKv, long? ff, long? keyLen,
        long? experts, long? expertsUsed, double? scaleFactor, long? scaleOrig, string? scaleType, double? rms)
    {
        bool any = false;
        if (!string.IsNullOrWhiteSpace(ctx.Options.ReferencePath))
        {
            any = true;
            CompareConfigFile(ctx, acc, ctx.Options.ReferencePath!, "the reference config", context, rope, emb, blocks, heads, headsKv, ff, keyLen, experts, expertsUsed, scaleFactor, scaleOrig, scaleType, rms);
        }
        if (!string.IsNullOrWhiteSpace(ctx.Options.ReferenceGgufPath))
        {
            any = true;
            CompareGguf(ctx, acc, arch, context, rope, emb, blocks, heads, headsKv, ff, keyLen, experts, expertsUsed, scaleFactor, scaleOrig, scaleType, rms);
        }
        if (ctx.Options.Online && !string.IsNullOrWhiteSpace(ctx.BaseRepo))
        {
            any = true;
            if (ctx.BaseIsGuess && ctx.BaseNote is not null) acc.Detail(ctx.BaseNote);
            ctx.EnsureConfig();
            if (ctx.ConfigDoc is null)
                acc.Raise(CheckStatus.Warning, OnlineReference.Failed(ctx.ConfigError),
                    "The local settings were still checked. Run again when the original maker's config.json can be read.");
            else
                CompareConfigElement(acc, ctx.ConfigDoc.RootElement, ctx.BaseRepo!, context, rope, emb, blocks, heads, headsKv, ff, keyLen, experts, expertsUsed, scaleFactor, scaleOrig, scaleType, rms);
        }
        else if (!any)
        {
            if (ctx.Options.Online && string.IsNullOrWhiteSpace(ctx.BaseRepo))
                acc.Detail("No matching Hugging Face base repo found for online comparison.");
            else if (acc.Result.Status == CheckStatus.Good)
                acc.Detail("Compared with nothing; settings look self-consistent.");
            else
                acc.Detail("Not compared with a reference file.");
            if (!string.IsNullOrWhiteSpace(ctx.BaseNote)) acc.Detail(ctx.BaseNote);
            else if (string.IsNullOrWhiteSpace(ctx.BaseRepo))
                acc.Data("reference", "not-checked");
        }
    }

    private static void CompareConfigFile(CheckContext ctx, Accum acc, string path, string source,
        long? context, double? rope, long? emb, long? blocks, long? heads, long? headsKv, long? ff, long? keyLen,
        long? experts, long? expertsUsed, double? scaleFactor, long? scaleOrig, string? scaleType, double? rms)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or System.Text.DecoderFallbackException)
        {
            acc.Raise(CheckStatus.Warning, "The reference config could not be read.",
                "Check that --reference points at a Hugging Face config.json.");
            return;
        }
        ctx.Track(doc);
        CompareConfigElement(acc, doc.RootElement, source, context, rope, emb, blocks, heads, headsKv, ff, keyLen, experts, expertsUsed, scaleFactor, scaleOrig, scaleType, rms);
    }

    private static void CompareConfigElement(Accum acc, JsonElement root, string source,
        long? context, double? rope, long? emb, long? blocks, long? heads, long? headsKv, long? ff, long? keyLen,
        long? experts, long? expertsUsed, double? scaleFactor, long? scaleOrig, string? scaleType, double? rms)
    {
        void Num(string label, double? local, string[] paths, bool shape, string? meaning = null, string? what = null)
        {
            if (local is null) return;
            if (!JsonPick.TryNumPreferText(root, paths, out var remote, out _)) return;
            if (JsonPick.Close(local.Value, remote)) return;
            if (shape)
                acc.Raise(CheckStatus.Bad, "not the same model shape as " + source,
                    "Don't use this file as a copy of that model. Get the file that matches the original.");
            else
                acc.Raise(CheckStatus.Warning,
                    label + " is " + JsonPick.Num(local.Value) + " in this file and " + JsonPick.Num(remote) + " in " + source + ". " + (meaning ?? "A context or rope difference can make long answers break down."),
                    what ?? "If long answers fall apart, this setting is a likely cause. Name the key and keep a file whose value matches the original, or set it on purpose when you load.");
            acc.Detail(label + ": this file " + JsonPick.Num(local.Value) + ", " + source + " " + JsonPick.Num(remote) + ".");
        }

        Num("context_length", context, new[] { "max_position_embeddings" }, false, "A different context can make long answers break down.");
        Num("rope.freq_base", rope, new[] { "rope_theta", "rope_parameters.rope_theta" }, false, "A different rope base can make long answers break down.");
        Num("embedding_length", emb, new[] { "hidden_size" }, true);
        double? blocksCompared = blocks;
        if (blocks is long bl && JsonPick.TryNumPreferText(root, new[] { "num_hidden_layers" }, out var hidden, out _)
            && JsonPick.TryNumPreferText(root, new[] { "mtp_num_hidden_layers", "num_nextn_predict_layers" }, out var mtp, out _)
            && mtp > 0 && Math.Abs(bl - (hidden + mtp)) < 0.5)
        {
            // llama.cpp counts the extra next-token prediction (MTP) layers in block_count.
            blocksCompared = hidden;
            acc.Detail("block_count " + bl + " = " + JsonPick.Num(hidden) + " layers + " + JsonPick.Num(mtp) + " next-token prediction layer(s) in " + source + ".");
        }
        Num("block_count", blocksCompared, new[] { "num_hidden_layers" }, true);
        Num("feed_forward_length", ff, new[] { "intermediate_size" }, true);
        Num("head_count", heads, new[] { "num_attention_heads" }, true);
        Num("head_count_kv", headsKv, new[] { "num_key_value_heads" }, true);
        Num("key_length", keyLen, new[] { "head_dim" }, true);
        Num("expert_count", experts, new[] { "num_experts", "num_local_experts" }, true);
        Num("expert_used_count", expertsUsed, new[] { "num_experts_per_tok" }, true);
        Num("rope.scaling.factor", scaleFactor, new[] { "rope_scaling.factor" }, false);
        Num("rope.scaling.original_context_length", scaleOrig, new[] { "rope_scaling.original_max_position_embeddings" }, false);
        Num("layer_norm_rms_epsilon", rms, new[] { "rms_norm_eps" }, false,
            "A different RMS norm epsilon changes how each layer is scaled.",
            "A small difference is usually harmless. A large one means this file was not exported with the original settings.");
        _ = scaleType;
    }

    private static void CompareGguf(CheckContext ctx, Accum acc, string? arch,
        long? context, double? rope, long? emb, long? blocks, long? heads, long? headsKv, long? ff, long? keyLen,
        long? experts, long? expertsUsed, double? scaleFactor, long? scaleOrig, string? scaleType, double? rms)
    {
        GgufFile g;
        try { g = GgufFile.Read(ctx.Options.ReferenceGgufPath!); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GgufFormatException)
        {
            acc.Raise(CheckStatus.Warning, "The reference GGUF could not be read.",
                "Check that --reference-gguf points at a GGUF file.");
            return;
        }
        var meta = g.Metadata;
        string remoteArch = meta.TryGetValue("general.architecture", out var a) && a is string s ? s : arch ?? "";
        string K(string suffix) => string.IsNullOrWhiteSpace(remoteArch) ? suffix : remoteArch + "." + suffix;
        long? L(params string[] keys)
        {
            foreach (var k in keys)
                if (meta.TryGetValue(k, out var v) && MetaNumbers.AsLong(v) is long n) return n;
            return null;
        }
        double? D(params string[] keys)
        {
            foreach (var k in keys)
                if (meta.TryGetValue(k, out var v) && MetaNumbers.AsDouble(v) is double n) return n;
            return null;
        }
        const string source = "the reference GGUF";
        void One(string label, double? local, double? remote, bool shape, string meaning, string? what = null)
        {
            if (local is null || remote is null || JsonPick.Close(local.Value, remote.Value)) return;
            if (shape)
                acc.Raise(CheckStatus.Bad, "not the same model shape as " + source,
                    "Don't use this file as a copy of that model. Get the file that matches the original.");
            else
                acc.Raise(CheckStatus.Warning,
                    label + " is " + JsonPick.Num(local.Value) + " in this file and " + JsonPick.Num(remote.Value) + " in " + source + ". " + meaning,
                    what ?? "If long answers fall apart, this setting is a likely cause. Prefer a file whose value matches the reference.");
            acc.Detail(label + ": this file " + JsonPick.Num(local.Value) + ", reference " + JsonPick.Num(remote.Value) + ".");
        }
        One("context_length", context, L(K("context_length")), false, "A different context can make long answers break down.");
        One("rope.freq_base", rope, D(K("rope.freq_base")), false, "A different rope base can make long answers break down.");
        One("embedding_length", emb, L(K("embedding_length")), true, "");
        One("block_count", blocks, L(K("block_count")), true, "");
        One("feed_forward_length", ff, L(K("feed_forward_length")), true, "");
        One("head_count", heads, L(K("attention.head_count"), K("head_count")), true, "");
        One("head_count_kv", headsKv, L(K("attention.head_count_kv"), K("head_count_kv")), true, "");
        One("key_length", keyLen, L(K("attention.key_length"), K("key_length")), true, "");
        One("expert_count", experts, L(K("expert_count")), true, "");
        One("expert_used_count", expertsUsed, L(K("expert_used_count")), true, "");
        One("rope.scaling.factor", scaleFactor, D(K("rope.scaling.factor")), false, "A different rope setting can make long answers break down.");
        One("rope.scaling.original_context_length", scaleOrig, L(K("rope.scaling.original_context_length")), false, "A different context can make long answers break down.");
        One("layer_norm_rms_epsilon", rms, D(K("attention.layer_norm_rms_epsilon"), K("layer_norm_rms_epsilon")), false,
            "A different RMS norm epsilon changes how each layer is scaled.",
            "A small difference is usually harmless. A large one means this file was not exported with the original settings.");
        _ = scaleType;
    }
}
