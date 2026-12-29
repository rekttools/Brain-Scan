using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrainScan.Core;

/// <summary>Check 2. Vocab size, special-token ids, and an optional compare with the original tokenizer.</summary>
internal static class TokenizerCheck
{
    // Only real special-token shapes. Plain XML-style tags such as <tools> or <IMPORTANT> are ordinary text.
    private static readonly Regex Special = new(@"<\|[^|\s<>]{1,80}\|>|<\uFF5C[^\uFF5C\s<>]{1,80}\uFF5C>|</?s>|<(?:bos|eos|pad|unk|start_of_turn|end_of_turn)>", RegexOptions.CultureInvariant);
    private static readonly string[] EndMarkers = { "end", "eos", "eot", "</s>", "im_end", "endoftext", "end_of_turn" };

    public static CheckResult Run(CheckContext ctx)
    {
        var acc = new Accum(2, "tokenizer", "Tokenizer");
        var model = ctx.Model;
        ctx.Progress?.Report("Checking tokenizer");
        if (!model.HeaderOk)
        {
            acc.Raise(CheckStatus.NotChecked, "The file header could not be read, so this check was skipped.");
            return acc.Result;
        }
        acc.Good("Tokenizer looks consistent.");

        var tokens = model.Tokens;
        if (model.TokensNote is not null) acc.Detail(model.TokensNote);
        if (tokens is null)
            acc.Raise(CheckStatus.Warning, "The token list could not be kept, so the tokenizer was only partly checked.",
                "The file may still load. A reference GGUF (--reference-gguf) can compare the hash if the list was hashed.");
        else acc.Data("token_count", tokens.Count.ToString(CultureInfo.InvariantCulture));
        if (model.TokensSha256 is not null) acc.Data("token_sha256", model.TokensSha256);

        int count = tokens?.Count ?? -1;
        long? embRows = Rows(model, "token_embd.weight");
        long? outRows = Rows(model, "output.weight");
        if (embRows is null)
            acc.Raise(CheckStatus.Warning, "No token_embd.weight tensor was found, so the vocab size could not be checked against the embeddings.",
                "A text model should have a token embedding. If this is not a text model, you can ignore this.");
        else if (count >= 0)
            CompareCount(acc, "token embedding", embRows.Value, count);
        if (outRows is not null && count >= 0)
            CompareCount(acc, "output.weight", outRows.Value, count);
        if (embRows is not null) acc.Data("embedding_rows", embRows.Value.ToString(CultureInfo.InvariantCulture));

        if (string.IsNullOrWhiteSpace(model.Str("tokenizer.ggml.model")))
            acc.Raise(CheckStatus.Warning, "The tokenizer type (tokenizer.ggml.model) is missing, so the loader has to guess.",
                "The model may still load. If answers look wrong, re-export it with the tokenizer type set.");

        CheckId(acc, model, tokens, "bos", "tokenizer.ggml.bos_token_id", count, endMarker: false);
        CheckId(acc, model, tokens, "eos", "tokenizer.ggml.eos_token_id", count, endMarker: true);
        CheckId(acc, model, tokens, "pad", "tokenizer.ggml.padding_token_id", count, endMarker: false);
        CheckId(acc, model, tokens, "unk", "tokenizer.ggml.unknown_token_id", count, endMarker: false);
        CheckId(acc, model, tokens, "eot", "tokenizer.ggml.eot_token_id", count, endMarker: true);
        CheckId(acc, model, tokens, "sep", "tokenizer.ggml.seperator_token_id", count, endMarker: false);
        CheckId(acc, model, tokens, "cls", "tokenizer.ggml.cls_token_id", count, endMarker: false);
        if (tokens is not null && tokens.Count > 0)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int dupCount = 0;
            string? dupSpecial = null;
            int bidiTokenId = -1;
            for (int i = 0; i < tokens.Count; i++)
            {
                var tok = tokens[i];
                if (bidiTokenId < 0 && ContainsBidiOverride(tok)) bidiTokenId = i;
                if (string.IsNullOrEmpty(tok)) continue;
                if (!seen.Add(tok))
                {
                    dupCount++;
                    if (dupSpecial is null && Special.IsMatch(tok)) dupSpecial = tok;
                }
            }
            if (bidiTokenId >= 0)
                acc.Raise(CheckStatus.Bad,
                    "Vocab token id " + bidiTokenId + " contains hidden Unicode bidirectional-override characters.",
                    "Hidden bidi characters in vocab tokens can disguise output or prompt boundaries. Inspect the tokenizer.");
            if (dupSpecial is not null)
                acc.Raise(CheckStatus.Bad,
                    "The special token " + dupSpecial + " appears more than once in the vocab.",
                    "Duplicate special tokens can break turn boundaries or stop sequences. Get a clean export.");
            else if (dupCount > Math.Max(10, tokens.Count / 100))
                acc.Raise(CheckStatus.Warning,
                    "The vocab contains " + dupCount + " duplicate token entries.",
                    "Duplicate tokens waste vocab slots and may indicate a broken tokenizer export.");
        }

        if (tokens is not null)
        {
            var templates = TemplateSources(model);
            var missing = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (_, text) in templates)
            {
                foreach (Match m in Special.Matches(text))
                    if (!tokens.Contains(m.Value)) missing.Add(m.Value);
            }
            foreach (var tok in missing.OrderBy(s => s, StringComparer.Ordinal))
                acc.Raise(CheckStatus.Warning,
                    "The chat template uses " + tok + " but that token is not in the vocab, so turn boundaries may be missed.",
                    "Answers may be messy or never stop. Use a template whose special tokens are in this vocab.");
        }

        CompareReference(ctx, acc, tokens, count);
        if (acc.Result.Status == CheckStatus.Good)
            acc.SetGoodReason(acc.Result.Reason.Length == 0 ? "Tokenizer looks consistent." : acc.Result.Reason);
        return acc.Result;
    }

    private static void CompareCount(Accum acc, string what, long rows, int count)
    {
        long diff = rows - count;
        if (diff == 0) return;
        if (diff > 0 && diff < 1024)
        {
            acc.Detail(what + " has " + diff + " extra rows (a small vocab pad). That is normal.");
            return;
        }
        if (diff < 0)
            acc.Raise(CheckStatus.Bad,
                "The " + what + " has " + rows + " rows but the vocab has " + count + " tokens, so some tokens have no vector.",
                "This file's vocab and embeddings do not match. Get another copy.");
        else
            acc.Raise(CheckStatus.Warning,
                "The " + what + " has " + rows + " rows, " + diff + " more than the " + count + " tokens. That is more padding than usual.",
                "The model may still load. If it does not, the vocab and the embedding were not exported together.");
    }

    private static void CheckId(Accum acc, ModelData model, IReadOnlyList<string>? tokens, string label, string key, int count, bool endMarker)
    {
        var id = model.Long(key);
        if (id is null) return;
        acc.Data(label + "_id", id.Value.ToString(CultureInfo.InvariantCulture));
        if (count >= 0 && (id.Value < 0 || id.Value >= count))
        {
            acc.Raise(CheckStatus.Bad,
                "The " + label + " id " + id.Value + " is outside the vocab (0 to " + (count - 1) + ").",
                "The tokenizer metadata does not match the token list. Answers may never stop, or the loader may reject the file.");
            return;
        }
        if (!endMarker || tokens is null || id.Value < 0 || id.Value >= tokens.Count) return;
        var text = tokens[(int)id.Value];
        acc.Data(label + "_token", text);
        if (!EndMarkers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase)))
            acc.Raise(CheckStatus.Warning,
                "The " + label + " token is \"" + text + "\", which does not look like an end marker. Answers may never stop.",
                "Check the eos or eot token. If it is not a real end marker, the model may keep writing.");
    }

    private static bool IsEnd(string text) => EndMarkers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase));
    private static bool ContainsBidiOverride(string text)
    {
        foreach (char c in text)
            if (c is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')) return true;
        return false;
    }

    private static long? Rows(ModelData model, string name)
    {
        var t = model.Health.Tensors.FirstOrDefault(t => t.Name == name);
        if (t is null || t.Dims.Length == 0) return null;
        if (t.Dims.Length == 1) return (long)t.Dims[0];
        return (long)t.Dims[1];
    }

    internal static List<(string Source, string Text)> TemplateSources(ModelData model)
    {
        var list = new List<(string, string)>();
        foreach (var kv in model.Meta)
        {
            if (kv.Value is not string text || text.Length == 0) continue;
            if (kv.Key == "tokenizer.chat_template" || kv.Key.StartsWith("tokenizer.chat_template.", StringComparison.Ordinal))
                list.Add(("GGUF " + kv.Key, text));
            else if (MetaValue.IsSystemPrompt(kv.Key) && !list.Exists(item => string.Equals(item.Item2, text, StringComparison.Ordinal)))
                list.Add(("GGUF " + kv.Key, text));
        }
        if (model.OllamaTemplates.Count > 0)
        {
            foreach (var text in model.OllamaTemplates) list.Add(("Ollama template layer", text));
        }
        else if (!string.IsNullOrEmpty(model.OllamaTemplate)) list.Add(("Ollama template layer", model.OllamaTemplate));
        if (model.OllamaSystems.Count > 0)
        {
            foreach (var text in model.OllamaSystems) list.Add(("Ollama system layer", text));
        }
        else if (!string.IsNullOrEmpty(model.OllamaSystem)) list.Add(("Ollama system layer", model.OllamaSystem));
        foreach (var extra in model.ExtraTexts)
            if (!string.IsNullOrEmpty(extra.Text)) list.Add(extra);
        return list;
    }

    private static void CompareReference(CheckContext ctx, Accum acc, IReadOnlyList<string>? tokens, int count)
    {
        if (!string.IsNullOrWhiteSpace(ctx.Options.ReferenceGgufPath))
        {
            try
            {
                var g = GgufFile.Read(ctx.Options.ReferenceGgufPath, new GgufReadOptions { KeepTokenizer = true });
                if (g.TokenizerTokensSha256 is not null && ctx.Model.TokensSha256 is not null
                    && !string.Equals(g.TokenizerTokensSha256, ctx.Model.TokensSha256, StringComparison.OrdinalIgnoreCase))
                    acc.Raise(CheckStatus.Bad, "The token list is not the same as the reference GGUF.",
                        "These are not the same tokenizer. Don't mix them.");
                else if (g.TokenizerTokensSha256 is not null && ctx.Model.TokensSha256 is not null)
                    acc.Detail("Token list hash matches the reference GGUF.");
                CompareId(acc, ctx.Model, g, "tokenizer.ggml.eos_token_id", "eos", bad: true);
                CompareId(acc, ctx.Model, g, "tokenizer.ggml.bos_token_id", "bos", bad: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GgufFormatException)
            {
                acc.Raise(CheckStatus.Warning, "The reference GGUF tokenizer could not be read.",
                    "Check that --reference-gguf points at a GGUF file.");
            }
        }

        if (ctx.Options.Online && !string.IsNullOrWhiteSpace(ctx.BaseRepo))
        {
            ctx.EnsureTokenizerFiles();
            if (ctx.TokenizerDoc is null && ctx.GenerationDoc is null)
                acc.Raise(CheckStatus.Warning, OnlineReference.Failed(ctx.TokenizerError),
                    "The local tokenizer was still checked. Run again when the original maker's tokenizer files can be read.");
            else
                CompareOnline(ctx, acc, tokens, count);
        }
        else if (string.IsNullOrWhiteSpace(ctx.Options.ReferenceGgufPath))
        {
            if (ctx.Options.Online && string.IsNullOrWhiteSpace(ctx.BaseRepo))
                acc.Detail("Not compared with the original tokenizer (no matching Hugging Face base repo found).");
            else
                acc.Detail("Not compared with the original tokenizer. Run with --online or --reference-gguf.");
            acc.Data("reference", "not-checked");
        }
    }

    private static void CompareId(Accum acc, ModelData model, GgufFile reference, string key, string label, bool bad)
    {
        if (!model.Meta.TryGetValue(key, out var localRaw) || MetaNumbers.AsLong(localRaw) is not long local) return;
        if (!reference.Metadata.TryGetValue(key, out var remoteRaw) || MetaNumbers.AsLong(remoteRaw) is not long remote) return;
        if (local == remote) return;
        var status = bad ? CheckStatus.Bad : CheckStatus.Warning;
        acc.Raise(status, "The " + label + " id is " + local + " in this file and " + remote + " in the reference GGUF.",
            bad ? "The end-of-sequence token does not match. Answers may never stop, or they may stop at the wrong time."
                : "The special-token ids differ. Check that this is the tokenizer you expect.");
    }

    private static void CompareOnline(CheckContext ctx, Accum acc, IReadOnlyList<string>? tokens, int count)
    {
        var root = ctx.TokenizerDoc?.RootElement;
        var gen = ctx.GenerationDoc?.RootElement;
        long? RemoteId(string name)
        {
            foreach (var el in new JsonElement?[] { root, gen })
            {
                if (el is null || el.Value.ValueKind != JsonValueKind.Object) continue;
                if (!el.Value.TryGetProperty(name, out var v)) continue;
                var list = JsonPick.IntList(v);
                if (list.Count > 0) return list[0];
            }
            return null;
        }
        List<long> RemoteIds(string name)
        {
            foreach (var el in new JsonElement?[] { gen, root })
            {
                if (el is null || el.Value.ValueKind != JsonValueKind.Object || !el.Value.TryGetProperty(name, out var v)) continue;
                var list = JsonPick.IntList(v);
                if (list.Count > 0) return list;
            }
            return new List<long>();
        }

        var localEos = ctx.Model.Long("tokenizer.ggml.eos_token_id");
        var remoteEos = RemoteIds("eos_token_id");
        bool localEosIsEnd = tokens is not null && localEos is long le && le >= 0 && le < tokens.Count && IsEnd(tokens[(int)le]);
        if (localEos is long eos0 && remoteEos.Count > 0 && !remoteEos.Contains(eos0) && localEosIsEnd
            && remoteEos.All(id => tokens is not null && id >= 0 && id < tokens.Count && IsEnd(tokens[(int)id])))
            acc.Detail("This file ends turns with \"" + tokens![(int)eos0] + "\" (id " + eos0 + "). " + ctx.BaseRepo + " uses id " + string.Join(" or ", remoteEos)
                + ". Both are real end markers in this vocab, which is normal for a chat version of a base model.");
        else if (localEos is long eos && remoteEos.Count > 0 && !remoteEos.Contains(eos))
            acc.Raise(CheckStatus.Bad,
                "The eos id is " + eos + " in this file and " + string.Join(" or ", remoteEos) + " in " + ctx.BaseRepo + ".",
                "The end token does not match the original. Answers may never stop, or they may stop at the wrong time.");

        var localBos = ctx.Model.Long("tokenizer.ggml.bos_token_id");
        var remoteBos = RemoteId("bos_token_id");
        if (localBos is long bos && remoteBos is long rbos && bos != rbos)
            acc.Raise(CheckStatus.Warning, "The bos id is " + bos + " in this file and " + rbos + " in " + ctx.BaseRepo + ".",
                "The start token does not match the original. Check that this is the tokenizer you expect.");

        if (tokens is not null && root is JsonElement tokRoot && tokRoot.ValueKind == JsonValueKind.Object)
        {
            CompareTokenString(acc, tokens, localBos, tokRoot, "bos_token", "bos", bad: false, ctx.BaseRepo!);
            CompareTokenString(acc, tokens, localEos, tokRoot, "eos_token", "eos", bad: true, ctx.BaseRepo!);
        }
        long? vocab = null;
        if (root is JsonElement r && r.ValueKind == JsonValueKind.Object && r.TryGetProperty("vocab_size", out var v1))
            vocab = JsonPick.IntList(v1).Cast<long?>().FirstOrDefault();
        if (vocab is null) ctx.EnsureConfig();
        if (vocab is null && ctx.ConfigDoc is not null && JsonPick.TryNumPreferText(ctx.ConfigDoc.RootElement, new[] { "vocab_size" }, out var vd, out _))
            vocab = (long)vd;
        if (vocab is long vocabSize && count >= 0)
        {
            long diff = vocabSize - count;
            if (diff == 0 || (diff > 0 && diff < 1024))
                acc.Detail("Original vocab_size " + vocabSize + " matches this vocab" + (diff > 0 ? " with a small pad." : "."));
            else
                acc.Raise(CheckStatus.Warning, "The original vocab_size is " + vocabSize + " and this file has " + count + " tokens.",
                    "The tokenizer may not be the original one. Check the base model.");
        }
    }

    private static void CompareTokenString(Accum acc, IReadOnlyList<string> tokens, long? id, JsonElement root, string key, string label, bool bad, string source)
    {
        if (id is null || id.Value < 0 || id.Value >= tokens.Count) return;
        if (!root.TryGetProperty(key, out var el)) return;
        var remote = JsonPick.TokenText(el);
        if (string.IsNullOrEmpty(remote)) return;
        var local = tokens[(int)id.Value];
        if (string.Equals(local, remote, StringComparison.Ordinal)) return;
        if (bad && IsEnd(local) && IsEnd(remote) && tokens.Contains(remote))
        {
            acc.Detail("The " + label + " token is \"" + local + "\" in this file and \"" + remote + "\" in " + source
                + ". Both are end markers in this vocab, which is normal for a chat version of a base model.");
            return;
        }
        acc.Raise(bad ? CheckStatus.Bad : CheckStatus.Warning,
            "The " + label + " token is \"" + local + "\" in this file and \"" + remote + "\" in " + source + ".",
            bad ? "The end token text does not match the original. Answers may never stop."
                : "A special token does not match the original. Check that this is the tokenizer you expect.");
    }
}
