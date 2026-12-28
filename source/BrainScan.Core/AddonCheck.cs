using System.Globalization;
using System.Text.RegularExpressions;

namespace BrainScan.Core;

/// <summary>
/// Check 8. An image or audio add-on (mmproj) next to the model, passed with --mmproj,
/// or named by an Ollama projector layer. Looks only in the model's own folder.
/// </summary>
internal static class AddonCheck
{
    public static CheckResult Run(CheckContext ctx)
    {
        var acc = new Accum(8, "addon", "Add-on files");
        ctx.Progress?.Report("Checking add-on files");
        if (!ctx.Model.HeaderOk)
        {
            acc.Raise(CheckStatus.NotChecked, "The file header could not be read, so this check was skipped.");
            return acc.Result;
        }

        var path = Locate(ctx, acc, out var source);
        if (path is null)
        {
            if (string.IsNullOrWhiteSpace(acc.Result.Reason))
                acc.Raise(CheckStatus.NotChecked, "No image add-on found; that's normal for text-only models. Not a failure.");
            return acc.Result;
        }

        acc.Data("source", source);
        acc.Detail("Add-on from " + source + ": " + ctx.Label(path) + ".");
        if (!File.Exists(path))
        {
            acc.Raise(CheckStatus.Warning, "The image add-on file was not found.",
                "Check the --mmproj path, or remove it if this model does not use images.");
            return acc.Result;
        }

        GgufFile header;
        try { header = GgufFile.Read(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GgufFormatException)
        {
            acc.Raise(CheckStatus.Warning, "The image add-on could not be read.",
                "Check that the file is a GGUF add-on. If it is damaged, get another copy.");
            return acc.Result;
        }

        var arch = header.Metadata.TryGetValue("general.architecture", out var a) && a is string s ? s : null;
        if (!string.IsNullOrWhiteSpace(arch)) acc.Data("architecture", arch);
        if (!string.Equals(arch, "clip", StringComparison.OrdinalIgnoreCase))
            acc.Raise(CheckStatus.Warning, "This image add-on's layout is not one Brain Scan recognizes.",
                "A loader may still accept it. If images fail, use an add-on built for this model.");

        bool vision = Flag(header, "clip.has_vision_encoder") || Flag(header, "clip.has_audio_encoder") || Flag(header, "clip.audio.has_audio_encoder");
        if (!vision)
            acc.Raise(CheckStatus.Warning, "This add-on does not say it has a vision or audio encoder.",
                "It may still be a text projector. If images fail, check clip.has_vision_encoder.");

        if (header.Metadata.TryGetValue("clip.projector_type", out var pt) && pt is string projector && projector.Length > 0)
        {
            acc.Data("projector_type", projector);
            acc.Detail("Projector type: " + projector + ".");
        }

        CompareSize(ctx, acc, header);
        CompareNames(ctx, acc, header, path);
        ScanHealth(ctx, acc, path);
        if (acc.Result.Status == CheckStatus.Good)
            acc.SetGoodReason("The image add-on matches this model's embedding size.");
        return acc.Result;
    }

    private static string? Locate(CheckContext ctx, Accum acc, out string source)
    {
        source = "";
        if (!string.IsNullOrWhiteSpace(ctx.Options.MmprojPath))
        {
            source = "--mmproj";
            return ctx.Options.MmprojPath;
        }
        if (!string.IsNullOrWhiteSpace(ctx.Model.OllamaProjector))
        {
            source = "the Ollama projector layer";
            return ctx.Model.OllamaProjector;
        }
        var file = ctx.Model.Health.Files.FirstOrDefault()?.Path ?? ctx.Model.Health.Path;
        var dir = string.IsNullOrWhiteSpace(file) ? null : Path.GetDirectoryName(file);
        if (string.IsNullOrWhiteSpace(dir)) return null;
        if (string.Equals(Path.GetFileName(dir), "blobs", StringComparison.OrdinalIgnoreCase)) return null;
        List<string> hits;
        try
        {
            hits = new List<string>();
            foreach (var candidate in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(candidate);
                if (!name.StartsWith("mmproj", StringComparison.OrdinalIgnoreCase)) continue;
                if (!name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(candidate, file, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
                hits.Add(candidate);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        if (hits.Count > 1)
        {
            acc.Raise(CheckStatus.Warning, "More than one image add-on sits next to this model.",
                "Pass --mmproj with the file you want checked.");
            return null;
        }
        if (hits.Count == 1)
        {
            source = "a sibling file";
            return hits[0];
        }
        return null;
    }

    private static void CompareSize(CheckContext ctx, Accum acc, GgufFile header)
    {
        var model = ctx.Model;
        var arch = model.Arch;
        long? emb = model.Long(string.IsNullOrWhiteSpace(arch) ? "embedding_length" : arch + ".embedding_length");
        long? proj = Long(header, "clip.vision.projection_dim") ?? Long(header, "clip.audio.projection_dim");
        long merge = Long(header, "clip.vision.spatial_merge_size") ?? 1;
        if (merge <= 0) merge = 1;
        string how;
        if (proj is long declared)
            how = "clip projection_dim " + declared.ToString(CultureInfo.InvariantCulture);
        else
        {
            proj = LastOutDim(header);
            how = proj is null ? "no projection size found" : "out-dim of the last projection tensor (" + proj.Value.ToString(CultureInfo.InvariantCulture) + ")";
        }
        acc.Data("projection_out", proj?.ToString(CultureInfo.InvariantCulture));
        acc.Data("embedding_length", emb?.ToString(CultureInfo.InvariantCulture));
        acc.Data("spatial_merge_size", merge.ToString(CultureInfo.InvariantCulture));
        if (proj is null || emb is null)
        {
            acc.Raise(CheckStatus.Warning, "This image add-on's layout is not one Brain Scan recognizes.",
                "The projector output size or the model's embedding size is missing, so they could not be compared.");
            acc.Detail("Size rule: " + how + ". No comparison was possible.");
            return;
        }
        long outDim = proj.Value;
        long embedding = emb.Value;
        long mergeSq = merge * merge;
        bool exact = outDim == embedding;
        bool timesMerge = merge > 1 && outDim * mergeSq == embedding;
        bool overMerge = merge > 1 && outDim == embedding * mergeSq;
        string rule = exact
            ? "out-dim " + outDim + " equals embedding_length " + embedding
            : timesMerge
                ? "out-dim " + outDim + " times merge " + merge + " squared equals embedding_length " + embedding
                : overMerge
                    ? "out-dim " + outDim + " equals embedding_length " + embedding + " times merge " + merge + " squared"
                    : "out-dim " + outDim + " does not match embedding_length " + embedding + " (merge " + merge + ")";
        acc.Detail("Size rule: " + how + ". " + rule + ".");
        if (exact || timesMerge || overMerge) return;
        acc.Raise(CheckStatus.Bad, "This image add-on was made for a different model; it will crash or give nonsense.",
            "Use the image add-on that was built for this model.");
    }

    private static long? LastOutDim(GgufFile header)
    {
        GgufTensorInfo? preferred = null;
        GgufTensorInfo? any = null;
        foreach (var t in header.Tensors)
        {
            if (t.Dims.Length < 2) continue;
            var n = t.Name;
            bool named = n.StartsWith("mm.", StringComparison.Ordinal) || n.StartsWith("mm_", StringComparison.Ordinal) || n.StartsWith("v.", StringComparison.Ordinal);
            if (!named) continue;
            any = t;
            if (n.Contains("proj", StringComparison.OrdinalIgnoreCase)) preferred = t;
        }
        var pick = preferred ?? any;
        if (pick is null || pick.Dims.Length == 0) return null;
        var dim = pick.Dims[0];
        return dim > long.MaxValue ? null : (long)dim;
    }

    private static void CompareNames(CheckContext ctx, Accum acc, GgufFile header, string path)
    {
        string? addonName = header.Metadata.TryGetValue("general.name", out var n) && n is string ns ? ns : Path.GetFileName(path);
        var modelTokens = Tokens(ctx.Model.Str("general.name"), ctx.Model.DisplayName);
        var addonTokens = Tokens(addonName, Path.GetFileName(path));
        var modelRepo = BaseRepo.FromUrl(ctx.Model.Str("general.base_model.0.repo_url")) ?? ctx.BaseRepo;
        var addonRepo = BaseRepo.FromUrl(Str(header, "general.base_model.0.repo_url"));
        bool sharedRepo = modelRepo is not null && addonRepo is not null
            && string.Equals(modelRepo, addonRepo, StringComparison.OrdinalIgnoreCase);
        bool sharedToken = modelTokens.Overlaps(addonTokens);
        if (sharedRepo || sharedToken) return;
        if (modelTokens.Count == 0 || addonTokens.Count == 0) return;
        acc.Raise(CheckStatus.Warning, "The image add-on name doesn't overlap this model's name.",
            "Check that the add-on was built for this model. A mismatch can crash the loader or produce nonsense.");
    }

    private static void ScanHealth(CheckContext ctx, Accum acc, string path)
    {
        try
        {
            var health = HealthScanner.Scan(path, new ScanOptions { Mode = ScanMode.Quick, FollowSplits = false }, null, ctx.Cancel);
            acc.Detail("Add-on file health: " + health.Verdict + ".");
            if (health.Verdict == Verdict.Bad)
                acc.Raise(CheckStatus.Bad, "The image add-on file looks damaged.",
                    "The health scan names the problem. Get another copy of the add-on.");
            else if (health.Verdict == Verdict.Warning)
                acc.Raise(CheckStatus.Warning, "The image add-on file has a health warning.",
                    "Read the health findings before you load it with images.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            acc.Raise(CheckStatus.Warning, "The image add-on could not be read.",
                "Check that the file is readable.");
        }
    }

    private static HashSet<string> Tokens(params string?[] names)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            foreach (var raw in Regex.Split(name, @"[^A-Za-z0-9]+"))
            {
                if (raw.Length < 3) continue;
                if (raw.Equals("gguf", StringComparison.OrdinalIgnoreCase)) continue;
                if (raw.Equals("clip", StringComparison.OrdinalIgnoreCase)) continue;
                if (raw.Equals("mmproj", StringComparison.OrdinalIgnoreCase)) continue;
                if (raw.Equals("model", StringComparison.OrdinalIgnoreCase)) continue;
                set.Add(raw);
            }
        }
        return set;
    }

    private static bool Flag(GgufFile header, string key)
    {
        if (!header.Metadata.TryGetValue(key, out var v) || v is null) return false;
        if (v is bool b) return b;
        return MetaNumbers.AsLong(v) is long n && n != 0;
    }

    private static long? Long(GgufFile header, string key) =>
        header.Metadata.TryGetValue(key, out var v) ? MetaNumbers.AsLong(v) : null;

    private static string? Str(GgufFile header, string key) =>
        header.Metadata.TryGetValue(key, out var v) && v is string s && s.Length > 0 ? s : null;
}
