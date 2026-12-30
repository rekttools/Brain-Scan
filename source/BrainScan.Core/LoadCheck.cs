using System.Globalization;

namespace BrainScan.Core;

/// <summary>
/// Check 9. Known architecture and tensor types, plus the loader versions that are already installed.
/// --load-test talks to Ollama only, and never unloads a model that was already running.
/// </summary>
internal static class LoadCheck
{
    public static CheckResult Run(CheckContext ctx)
    {
        var acc = new Accum(9, "load", "Will it load");
        var model = ctx.Model;
        ctx.Progress?.Report("Checking whether it will load");
        if (!model.HeaderOk && model.Health.Tensors.Count == 0)
        {
            acc.Raise(CheckStatus.NotChecked, "The file header could not be read, so this check was skipped.");
            return acc.Result;
        }

        if (model.Health.Findings.Any(f => f.Code == "split-missing"))
        {
            acc.Raise(CheckStatus.Bad, "A part of this split model is missing, so the model cannot load.",
                "Download every part of the split model again.");
            return acc.Result;
        }

        var arch = model.Arch;
        bool knownArch = KnownArchitectures.Contains(arch);
        acc.Good(knownArch ? "This file uses a known architecture and known tensor types." : "All tensor types are known.");
        if (!string.IsNullOrWhiteSpace(arch)) acc.Data("architecture", arch);
        if (!knownArch)
            acc.Raise(CheckStatus.Warning, "Brain Scan doesn't know this architecture; your loader may need an update.",
                "Update Ollama or llama.cpp and try again. An older loader often cannot read a new architecture.");

        string? unknown = UnknownType(model);
        if (unknown is not null)
            acc.Raise(CheckStatus.Bad, "No loader Brain Scan knows can read this quant.",
                "The tensor " + unknown + " uses a type Brain Scan does not know. Update the loader, or use a quant it can read.");

        ShowLoaders(ctx, acc);

        if (!ctx.Options.LoadTest)
            return acc.Result;

        var name = ctx.OllamaModelName();
        if (string.IsNullOrWhiteSpace(name))
        {
            acc.Raise(CheckStatus.Warning, "A load test needs an Ollama model name.",
                "Pass --ollama NAME, or --ollama-model NAME when the file is already in Ollama.");
            return acc.Result;
        }
        if (ctx.Ollama is null)
        {
            acc.Raise(CheckStatus.Warning, "The load test was requested, but Ollama could not be reached on this machine, so the load test did not run.",
                "Start Ollama and run the load test again.");
            return acc.Result;
        }

        var ps = ctx.Ollama.GetRunning(ctx.Cancel);
        if (!ps.Ok)
        {
            var why = (ps.Error ?? "").Trim();
            if (why.Length == 0 || why == "Couldn't reach Ollama on this machine." || why == "Couldn't reach Ollama.")
                why = "Ollama could not be reached on this machine";
            else
                why = "Ollama could not be reached on this machine (" + why.TrimEnd('.') + ")";
            acc.Raise(CheckStatus.Warning, "The load test was requested, but " + why + ", so the load test did not run.",
                "Start Ollama and run the load test again.");
            return acc.Result;
        }
        if (ps.Models.Any(m => PromptChecks.SameModel(m, name)))
        {
            acc.Detail("Already loaded and running. No request was sent that could unload it.");
            if (acc.Result.Status == CheckStatus.Good)
                acc.SetGoodReason("Already loaded and running.");
            else
                acc.Detail("Already loaded and running.");
            return acc.Result;
        }

        var req = new OllamaGenerateRequest
        {
            Model = name,
            Prompt = "",
            NumCtx = ctx.Options.NumCtx,
            NumPredict = 1,
            KeepAliveZero = true,
            ThinkFalse = true,
        };
        var result = ctx.Ollama.Generate(req, ctx.Cancel);
        if (result.Ok)
        {
            acc.Detail("Ollama loaded it and keep_alive 0 unloaded that load.");
            if (acc.Result.Status == CheckStatus.Good)
                acc.SetGoodReason("Loaded in Ollama, then unloaded.");
            else if (!knownArch && unknown is null && acc.Result.Status == CheckStatus.Warning)
                acc.ForceGood("Loaded in Ollama, then unloaded. Brain Scan's list doesn't have this architecture yet, but your Ollama can load it.");
        }
        else
            acc.Raise(CheckStatus.Warning, "Ollama did not load it. " + (result.Error ?? "No error text."),
                "Check the model name and that Ollama is running. The file itself may still be fine.");
        return acc.Result;
    }

    private static string? UnknownType(ModelData model)
    {
        foreach (var header in model.Headers)
        {
            foreach (var t in header.Tensors)
                if (t.Type is null) return t.Name + " (" + t.TypeName + ")";
        }
        if (model.Headers.Count > 0) return null;
        foreach (var t in model.Health.Tensors)
            if (t.Type.StartsWith("type ", StringComparison.Ordinal)) return t.Name + " (" + t.Type + ")";
        return null;
    }

    private static void ShowLoaders(CheckContext ctx, Accum acc)
    {
        string? ollama = null;
        if (ctx.Ollama is not null)
        {
            var v = ctx.Ollama.GetVersion(ctx.Cancel);
            if (v.Ok && !string.IsNullOrWhiteSpace(v.Version)) ollama = v.Version.Trim();
        }
        if (ollama is null && ctx.Process is not null)
        {
            var p = ctx.Process.Run("ollama", "--version", 5000, ctx.Cancel);
            if (p.Ok && !string.IsNullOrWhiteSpace(p.Output)) ollama = FirstLine(p.Output);
        }

        string? llama = null;
        if (ctx.Process is not null)
        {
            if (!string.IsNullOrWhiteSpace(ctx.Options.LlamaCppPath))
            {
                var p = ctx.Process.Run(ctx.Options.LlamaCppPath, "--version", 5000, ctx.Cancel);
                if (p.Ok && !string.IsNullOrWhiteSpace(p.Output)) llama = FirstLine(p.Output);
            }
            else
            {
                foreach (var bin in new[] { "llama-server", "llama-cli" })
                {
                    var p = ctx.Process.Run(bin, "--version", 5000, ctx.Cancel);
                    if (p.Ok && !string.IsNullOrWhiteSpace(p.Output)) { llama = FirstLine(p.Output); break; }
                }
            }
        }

        if (ollama is not null)
        {
            acc.Data("ollama", ollama);
            acc.Detail("Ollama " + ollama + ".");
        }
        if (llama is not null)
        {
            acc.Data("llama_cpp", llama);
            acc.Detail("llama.cpp " + llama + ".");
        }
        if (ollama is null && llama is null)
            acc.Detail(ctx.Ollama is null && ctx.Process is null
                ? "Offline file check: local loader version probes were skipped."
                : "No Ollama or llama.cpp was found on this machine. That does not change this result.");
    }

    private static string FirstLine(string text)
    {
        var line = text.Replace("\r", "", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? text;
        return line.Length > 200 ? line[..200] : line.Trim();
    }
}
