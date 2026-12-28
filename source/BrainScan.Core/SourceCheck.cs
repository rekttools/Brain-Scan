using System.Globalization;
using System.Text.Json;

namespace BrainScan.Core;

/// <summary>
/// Check 7. Local hash ledger, metadata source fields, and an optional hub lookup.
/// The hub requests are GETs of public repo data only. The hash and the local path are never sent.
/// </summary>
internal static class SourceCheck
{
    private static readonly HashSet<string> Official = new(StringComparer.OrdinalIgnoreCase)
    {
        "Qwen", "meta-llama", "google", "mistralai", "microsoft", "deepseek-ai", "nvidia",
        "ibm-granite", "allenai", "HuggingFaceTB", "openai", "CohereForAI", "01-ai", "THUDM",
        "zai-org", "moonshotai", "tiiuae",
    };

    private static readonly HashSet<string> Quantizers = new(StringComparer.OrdinalIgnoreCase)
    {
        "ggml-org", "bartowski", "unsloth", "mradermacher", "lmstudio-community", "TheBloke",
        "QuantFactory", "MaziyarPanahi", "second-state", "NousResearch",
    };

    private static readonly string[] FineTuneWords = { "abliterated", "heretic", "uncensored", "decensored", "jailbreak" };

    public static CheckResult Run(CheckContext ctx)
    {
        var acc = new Accum(7, "source", "Source");
        var model = ctx.Model;
        ctx.Progress?.Report("Checking source");
        ShowMetadata(acc, model);

        var repo = SourceRepo(ctx);
        if (!string.IsNullOrWhiteSpace(repo)) acc.Data("source_repo", repo);

        bool ledgerRan = false;
        if (ctx.Options.NoLedger)
            acc.Raise(CheckStatus.NotChecked, "Change history was not recorded (--no-ledger). Not a failure.");
        else
            ledgerRan = UpdateLedger(ctx, acc);

        if (ctx.Options.Online && !string.IsNullOrWhiteSpace(repo))
            Lookup(ctx, acc, repo);
        else if (ctx.Options.Online)
        {
            acc.Raise(CheckStatus.NotChecked, "No source repo was found, so the original maker's files were not compared.");
            acc.Data("uploader", "not-checked");
        }
        else
        {
            acc.Raise(CheckStatus.NotChecked, "Optional, not requested. Couldn't check offline. Run again with --online to compare with the original maker's files.");
            acc.Data("uploader", "not-checked");
        }

        if (acc.Result.Status == CheckStatus.Good && ledgerRan && string.IsNullOrWhiteSpace(acc.Result.Reason))
            acc.SetGoodReason("Recorded this file's fingerprint (SHA-256) so later checks can spot changes.");
        return acc.Result;
    }

    private static void ShowMetadata(Accum acc, ModelData model)
    {
        void One(string key)
        {
            var v = model.Str(key);
            if (v is null) return;
            acc.Detail(key + ": " + v);
            acc.Data(key, v);
        }
        One("general.source.url");
        One("general.source.huggingface.repository");
        One("general.quantized_by");
        One("general.organization");
        One("general.license");
        foreach (var kv in model.Meta)
        {
            if (!kv.Key.StartsWith("general.base_model.", StringComparison.Ordinal)) continue;
            if (kv.Value is string s && s.Length > 0)
            {
                acc.Detail(kv.Key + ": " + s);
                acc.Data(kv.Key, s);
            }
        }
    }

    private static string? SourceRepo(CheckContext ctx)
    {
        if (!string.IsNullOrWhiteSpace(ctx.Options.SourceRepo) && BaseRepo.IdOk(ctx.Options.SourceRepo.Trim().Trim('/')))
            return ctx.Options.SourceRepo.Trim().Trim('/');
        if (!string.IsNullOrWhiteSpace(ctx.Model.OllamaSourceRepo) && ctx.Model.OllamaSourceRepo.Contains('/'))
            return ctx.Model.OllamaSourceRepo;
        var meta = ctx.Model.Str("general.source.huggingface.repository");
        if (meta is not null && BaseRepo.IdOk(meta.Trim().Trim('/'))) return meta.Trim().Trim('/');
        return null;
    }

    private static bool UpdateLedger(CheckContext ctx, Accum acc)
    {
        var path = string.IsNullOrWhiteSpace(ctx.Options.LedgerPath) ? LedgerStore.DefaultPath() : ctx.Options.LedgerPath!;
        List<LedgerStore.Entry> entries;
        try { entries = LedgerStore.Load(path, out var error); if (error is not null) { acc.Raise(CheckStatus.Warning, error, "Fix or move the ledger file and run again. Nothing was overwritten."); return false; } }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            acc.Raise(CheckStatus.Warning, "The ledger file could not be read.", "Fix or move the ledger file and run again.");
            return false;
        }

        var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);
        bool any = false;
        bool changed = false;
        string? firstSeen = null;
        foreach (var file in ctx.Model.Health.Files)
        {
            if (string.IsNullOrWhiteSpace(file.Sha256)) continue;
            any = true;
            var existing = entries.FirstOrDefault(e => LedgerStore.SamePath(e.Path, file.Path));
            var write = File.Exists(file.Path) ? File.GetLastWriteTimeUtc(file.Path).ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture) : "";
            if (existing is null)
            {
                entries.Add(new LedgerStore.Entry
                {
                    Path = file.Path,
                    FileName = Path.GetFileName(file.Path),
                    ModelNames = ctx.Model.Health.IsOllamaBlob ? ctx.Model.Health.ModelNames.ToList() : new List<string>(),
                    Size = file.Length,
                    LastWriteUtc = write,
                    Sha256 = file.Sha256,
                    FirstSeenUtc = now,
                    LastCheckedUtc = now,
                });
                acc.Detail(ctx.Label(file.Path) + " SHA-256 " + file.Sha256);
            }
            else
            {
                firstSeen ??= existing.FirstSeenUtc;
                if (!string.Equals(existing.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    changed = true;
                    acc.Detail(ctx.Label(file.Path) + " changed. Was " + existing.Sha256 + ", now " + file.Sha256 + ".");
                    existing.Sha256 = file.Sha256;
                }
                existing.Size = file.Length;
                existing.LastWriteUtc = write;
                existing.LastCheckedUtc = now;
                existing.FileName = Path.GetFileName(file.Path);
                existing.ModelNames = ctx.Model.Health.IsOllamaBlob ? ctx.Model.Health.ModelNames.ToList() : new List<string>();
            }
        }
        if (!any)
        {
            acc.Raise(CheckStatus.NotChecked, "No file hash was available, so the change history was not updated.");
            return false;
        }
        try { LedgerStore.Save(path, entries); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            acc.Raise(CheckStatus.Warning, "The ledger could not be saved.", "Check that the ledger folder can be written.");
            return false;
        }
        acc.Data("ledger", "updated");
        if (changed)
            acc.Raise(CheckStatus.Bad, "This file changed since you first checked it" + (firstSeen is null ? "." : " (first seen " + firstSeen + ")."),
                "Treat the file as different from the one you checked before. If you didn't replace it on purpose, get a fresh copy.");
        else if (firstSeen is null)
        {
            const string recorded = "Recorded this file's fingerprint (SHA-256) so later checks can spot changes.";
            acc.Detail(recorded);
            acc.SetGoodReason(recorded);
        }
        else
        {
            var same = "Unchanged since " + firstSeen + ".";
            acc.Detail(same);
            acc.SetGoodReason(same);
        }
        return true;
    }

    private static void Lookup(CheckContext ctx, Accum acc, string repo)
    {
        if (ctx.Hub is null)
        {
            acc.Raise(CheckStatus.NotChecked, "Couldn't reach the hub.");
            return;
        }
        ctx.Cancel.ThrowIfCancellationRequested();
        var info = ctx.Hub.Get(HubPaths.ModelApi(ctx.Options.HubUrl, repo), ctx.Cancel);
        if (!info.Ok || string.IsNullOrWhiteSpace(info.Body))
        {
            acc.Raise(CheckStatus.NotChecked, "Couldn't read the hub page for " + repo + ". " + (info.Error ?? ""));
            return;
        }
        string? author = null;
        try
        {
            using var doc = JsonDocument.Parse(info.Body);
            var root = doc.RootElement;
            author = root.TryGetProperty("author", out var a) ? a.GetString() : null;
            void Num(string name)
            {
                if (root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number)
                    acc.Data(name, v.ToString());
            }
            Num("downloads");
            Num("likes");
            if (root.TryGetProperty("createdAt", out var created) && created.ValueKind == JsonValueKind.String)
                acc.Data("createdAt", created.GetString() ?? "");
            if (root.TryGetProperty("gated", out var gated))
                acc.Data("gated", gated.ValueKind == JsonValueKind.True ? "true" : gated.ValueKind == JsonValueKind.False ? "false" : gated.ToString());
            if (root.TryGetProperty("cardData", out var card) && card.ValueKind == JsonValueKind.Object && card.TryGetProperty("base_model", out var bm))
                acc.Data("card_base_model", bm.ValueKind == JsonValueKind.String ? bm.GetString() ?? "" : bm.ToString());
        }
        catch (JsonException)
        {
            acc.Raise(CheckStatus.NotChecked, "The hub page for " + repo + " was not valid JSON.");
            return;
        }
        author ??= repo.Split('/')[0];
        acc.Data("author", author);
        var kind = AuthorKind(author);
        bool fine = IsFineTune(repo, ctx.Model);
        if (kind == "official")
            acc.Detail("Uploader " + author + " is an original maker.");
        else if (kind == "quantizer")
            acc.Detail("Uploader " + author + " is a well-known quantizer.");
        else if (fine)
            acc.Raise(CheckStatus.Warning,
                "This looks like a fine-tune from " + author + ", who is not a known original maker or quantizer. That is not proof of harm.",
                "Check that the base model and the uploader are what you expect.");
        else
            acc.Raise(CheckStatus.Warning,
                "Uploader " + author + " is not from the original maker or a well-known quantizer; check that the base model and uploader are what you expect.",
                "Look up the uploader and the base model before you trust this file.");

        ctx.Cancel.ThrowIfCancellationRequested();
        var tree = ctx.Hub.Get(HubPaths.ModelTree(ctx.Options.HubUrl, repo), ctx.Cancel);
        if (!tree.Ok || string.IsNullOrWhiteSpace(tree.Body))
        {
            acc.Detail("Couldn't read the published file list. " + (tree.Error ?? ""));
            return;
        }
        CompareTree(acc, ctx, tree.Body, repo);
    }

    private static void CompareTree(Accum acc, CheckContext ctx, string body, string repo)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(body); }
        catch (JsonException) { acc.Detail("The published file list was not valid JSON."); return; }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array) { acc.Detail("The published file list was not a list."); return; }
            foreach (var file in ctx.Model.Health.Files)
            {
                if (string.IsNullOrWhiteSpace(file.Sha256)) continue;
                JsonElement? match = null;
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var path = item.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
                    if (!path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) continue;
                    long size = 0;
                    if (item.TryGetProperty("lfs", out var lfs) && lfs.ValueKind == JsonValueKind.Object && lfs.TryGetProperty("size", out var ls) && ls.TryGetInt64(out var lsn))
                        size = lsn;
                    else if (item.TryGetProperty("size", out var s) && s.TryGetInt64(out var sn)) size = sn;
                    if (size == file.Length) { match = item; break; }
                }
                if (match is null)
                {
                    acc.Raise(CheckStatus.Bad, "No published file in " + repo + " has this size (" + file.Length.ToString(CultureInfo.InvariantCulture) + " bytes).",
                        "This copy may not be the file the uploader published. Check the repo and the file name.");
                    continue;
                }
                var oid = "";
                if (match.Value.TryGetProperty("lfs", out var lfs2) && lfs2.ValueKind == JsonValueKind.Object && lfs2.TryGetProperty("oid", out var o))
                    oid = o.GetString() ?? "";
                if (oid.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) oid = oid[7..];
                if (oid.Length == 0)
                {
                    acc.Detail("A published file has the same size, but it has no SHA-256 to compare.");
                    continue;
                }
                if (string.Equals(oid, file.Sha256, StringComparison.OrdinalIgnoreCase))
                    acc.SetGoodReason("Same file the uploader published.");
                else
                    acc.Raise(CheckStatus.Bad, "The size matches a published file in " + repo + ", but the SHA-256 does not. This is not the file the uploader published.",
                        "Don't treat this as the published file. Download it again from the uploader.");
            }
        }
    }

    private static string AuthorKind(string author)
    {
        if (Official.Contains(author)) return "official";
        if (Quantizers.Contains(author)) return "quantizer";
        return "unknown";
    }

    private static bool IsFineTune(string repo, ModelData model)
    {
        var blob = repo + " " + (model.Str("general.name") ?? "") + " " + model.DisplayName;
        return FineTuneWords.Any(w => blob.Contains(w, StringComparison.OrdinalIgnoreCase));
    }
}
