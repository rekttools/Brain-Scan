namespace BrainScan.Core;

/// <summary>
/// Runs the health scan and the nine checks. Network, Ollama, and process calls go through
/// the interfaces on <see cref="CheckOptions"/> when tests supply them.
/// </summary>
public static class ModelChecker
{
    public static ModelCheckReport Run(string path, CheckOptions options, IProgress<string>? progress, CancellationToken ct)
    {
        options ??= new CheckOptions();
        options.Scan ??= new ScanOptions();
        options.Scan.HashFiles = true;
        var nameIndex = options.Scan.NameIndex ??= new OllamaNameIndex();

        IHubClient? hub = options.Hub;
        IOllamaClient? ollama = options.Ollama;
        IProcessRunner? process = options.Process;
        bool ownHub = false, ownOllama = false, ownProcess = false;
        try
        {
            if (options.Online)
            {
                HttpHubClient.ValidateHubUrl(options.HubUrl);
                if (hub is null)
                {
                    hub = new HttpHubClient(options.HttpTimeoutSeconds);
                    ownHub = true;
                }
            }
            bool wantsOllama = options.LoadTest || options.PromptTestsOn
                || !string.IsNullOrWhiteSpace(options.OllamaName)
                || !string.IsNullOrWhiteSpace(options.OllamaModel)
                || !string.IsNullOrWhiteSpace(options.OllamaHost);
            bool wantsLoaderProbe = wantsOllama || !string.IsNullOrWhiteSpace(options.LlamaCppPath);
            if (ollama is null && wantsOllama)
            {
                ollama = new HttpOllamaClient(options.OllamaHost, options.HttpTimeoutSeconds);
                ownOllama = true;
            }
            if (process is null && wantsLoaderProbe)
            {
                process = new ProcessRunner();
                ownProcess = true;
            }

            ct.ThrowIfCancellationRequested();
            OllamaModels.Resolved? resolved = null;
            string scanPath;
            if (!string.IsNullOrWhiteSpace(options.OllamaName))
            {
                resolved = OllamaModels.Resolve(options);
                scanPath = resolved.WeightsPath;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(path))
                    throw new ArgumentException("Give a GGUF file, or --ollama NAME.");
                if (!File.Exists(path))
                    throw new FileNotFoundException("Not found: " + OllamaNameIndex.FullLabel(path, nameIndex.Lookup(path)));
                scanPath = path;
            }

            progress?.Report("Scanning file health");
            if (resolved is not null && resolved.ModelLayers.Count > 1)
            {
                options.Scan.Parts = resolved.ModelLayers
                    .Select(layer => new ScanPart { Path = layer.Path, FromName = layer.From })
                    .ToList();
            }
            var health = HealthScanner.Scan(scanPath, options.Scan, progress is null ? null : new ScanBridge(progress, OllamaNameIndex.ShortLabel(scanPath, nameIndex.Lookup(scanPath))), ct);

            var headers = new List<GgufFile>();
            var meta = new Dictionary<string, object?>(StringComparer.Ordinal);
            var promptSeen = new HashSet<string>(StringComparer.Ordinal);
            var promptAll = new List<(string Source, string Text)>();
            IReadOnlyList<string>? tokens = null;
            string? tokensHash = null;
            string? tokensNote = null;
            string? firstTokenHash = null;
            bool tokenCap = false;
            bool multiPart = health.Files.Count > 1;
            var readOpts = new GgufReadOptions { KeepTokenizer = true };
            foreach (var file in health.Files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var header = GgufFile.Read(file.Path, readOpts);
                    headers.Add(header);
                    var fileName = Path.GetFileName(file.Path);
                    foreach (var kv in header.Metadata)
                    {
                        if (MetaValue.IsPrompt(kv.Key) && kv.Value is string promptText && promptText.Length > 0 && promptSeen.Add(promptText))
                            promptAll.Add(("GGUF " + kv.Key + " in " + fileName, promptText));
                        meta.TryAdd(kv.Key, kv.Value);
                    }
                    if (multiPart && header.TokenizerTokensSha256 is not null)
                    {
                        if (firstTokenHash is null) firstTokenHash = header.TokenizerTokensSha256;
                        else if (!string.Equals(firstTokenHash, header.TokenizerTokensSha256, StringComparison.OrdinalIgnoreCase)
                            && !health.Findings.Any(f => f.Code == "tokenizer-conflict"))
                            health.Add(Severity.Warning, "tokenizer-conflict", "Tokenizer tokens differ between parts.", file: fileName);
                    }
                    if (multiPart && !tokenCap && !string.IsNullOrEmpty(header.TokenizerTokensNote))
                    {
                        tokenCap = true;
                        health.Add(Severity.Warning, "tokenizer-cap", header.TokenizerTokensNote, file: fileName);
                    }
                    if (tokens is null && header.TokenizerTokens is not null)
                    {
                        tokens = header.TokenizerTokens;
                        tokensHash = header.TokenizerTokensSha256;
                        tokensNote = header.TokenizerTokensNote;
                    }
                    else if (tokensHash is null && header.TokenizerTokensSha256 is not null)
                    {
                        tokensHash = header.TokenizerTokensSha256;
                        tokensNote ??= header.TokenizerTokensNote;
                    }
                }
                catch (Exception ex) when (ex is GgufFormatException or IOException or UnauthorizedAccessException)
                {
                    // The health scan already recorded a header failure.
                }
            }

            if (resolved is not null)
                OllamaModels.IncludeExtraLayers(health, resolved, options.Scan, ct);

            var extra = new List<(string Source, string Text)>();
            foreach (var item in promptAll)
            {
                bool inMeta = false;
                foreach (var kv in meta)
                {
                    if (kv.Value is string s && string.Equals(s, item.Text, StringComparison.Ordinal) && MetaValue.IsPrompt(kv.Key))
                    { inMeta = true; break; }
                }
                if (!inMeta) extra.Add(item);
            }

            var model = new ModelData
            {
                Health = health,
                Headers = headers,
                Meta = meta,
                Tokens = tokens,
                TokensSha256 = tokensHash,
                TokensNote = tokensNote,
                OllamaApiName = resolved?.ApiName,
                OllamaTemplate = resolved?.Template,
                OllamaSystem = resolved?.System,
                OllamaTemplates = resolved?.Templates ?? Array.Empty<string>(),
                OllamaSystems = resolved?.Systems ?? Array.Empty<string>(),
                ExtraTexts = extra,
                OllamaProjector = resolved?.ProjectorPath,
                OllamaSourceRepo = resolved?.SourceRepo,
            };
            var (repo, guess, note) = BaseRepo.Resolve(model, options);
            using var ctx = new CheckContext
            {
                Model = model,
                Options = options,
                Progress = progress,
                Cancel = ct,
                Hub = hub,
                Ollama = ollama,
                Process = process,
                BaseRepo = repo,
                BaseIsGuess = guess,
                BaseNote = note,
            };

            TempOllamaModel? temp = null;
            string? resolvedForRun = null;
            string? tempNote = null;
            if ((options.PromptTestsOn || options.LoadTest) && string.IsNullOrWhiteSpace(model.OllamaApiName)
                && string.IsNullOrWhiteSpace(options.OllamaModel) && string.IsNullOrWhiteSpace(options.OllamaName))
            {
                string? existing = health.IsOllamaBlob && health.ModelNames.Count > 0 ? health.ModelNames[0] : null;
                existing ??= TempOllamaModel.FindExistingByDigest(options, health.Files.FirstOrDefault()?.Sha256);
                if (existing is not null)
                {
                    resolvedForRun = existing;
                }
                else if (ollama is not null && process is not null)
                {
                    var ps = ollama.GetRunning(ct);
                    if (!ps.Ok)
                        tempNote = "Couldn't reach Ollama on this machine, so no temporary Ollama model was created for the prompt tests and load test.";
                    else if (ps.Models.Count > 0)
                        tempNote = "Another model is loaded in Ollama right now (" + string.Join(", ", ps.Models) + "), so Brain Scan did not create or load a temporary model. Prompt tests and the load test were skipped.";
                    else
                    {
                        temp = new TempOllamaModel();
                        var created = temp.Create(scanPath, process, progress, ct);
                        if (created is not null) resolvedForRun = created;
                        else { tempNote = temp.Note; }
                    }
                }
            }
            ctx.ResolvedOllamaModel = resolvedForRun;
            try
            {
            var report = new ModelCheckReport { Health = health, Notice = string.IsNullOrWhiteSpace(ollama?.Notice) ? null : ollama.Notice };
            var sent = new List<OllamaGenerateRequest>();
            report.Checks.Add(SettingsCheck.Run(ctx));
            ct.ThrowIfCancellationRequested();
            report.Checks.Add(TokenizerCheck.Run(ctx));
            ct.ThrowIfCancellationRequested();
            report.Checks.Add(TemplateCheck.Run(ctx));
            RemoveTemplateFindingsCoveredByCheck(health, ctx.Templates);
            ct.ThrowIfCancellationRequested();
            report.Checks.Add(PromptChecks.Backdoor(ctx, sent, ownsUnload: false));
            ct.ThrowIfCancellationRequested();
            report.Checks.Add(PromptChecks.Quality(ctx, sent, lastOwnsUnload: true));
            ct.ThrowIfCancellationRequested();
            report.Checks.Add(LabelRealityCheck.Run(ctx));
            ct.ThrowIfCancellationRequested();
            report.Checks.Add(SourceCheck.Run(ctx));
            ct.ThrowIfCancellationRequested();
            report.Checks.Add(AddonCheck.Run(ctx));
            ct.ThrowIfCancellationRequested();
            report.Checks.Add(LoadCheck.Run(ctx));
            foreach (var template in ctx.Templates)
                report.Templates.Add(template);
            if (tempNote is not null)
                foreach (var c in report.Checks.Where(c => c.Id is "backdoor" or "quality" or "load"))
                    c.Details.Insert(0, tempNote);
            return report;
            }
            finally
            {
                if (temp is not null)
                {
                    // Always unload the temporary model (keep_alive 0) and remove it, also on Ctrl-C.
                    if (temp.Name is not null && ollama is not null)
                    {
                        progress?.Report("Unloading & cleaning up...");
                        try { ollama.Generate(new OllamaGenerateRequest { Model = temp.Name, Prompt = "", NumPredict = 1, KeepAliveZero = true }, CancellationToken.None); } catch (Exception) { }
                    }
                    temp.Cleanup(progress);
                }
            }
        }
        finally
        {
            if (ownHub && hub is IDisposable hubDispose) hubDispose.Dispose();
            if (ownOllama && ollama is IDisposable ollamaDispose) ollamaDispose.Dispose();
            if (ownProcess && process is IDisposable processDispose) processDispose.Dispose();
        }
    }

    private sealed class ScanBridge : IProgress<ScanProgress>
    {
        private readonly IProgress<string> _progress;
        private readonly string _label;
        public ScanBridge(IProgress<string> progress, string label) { _progress = progress; _label = label; }
        public void Report(ScanProgress value)
        {
            if (value.OverallTotal > 0)
            {
                _progress.Report(Fmt.PhaseLine(value.Stage, value.OverallDone, value.OverallTotal));
                return;
            }
            _progress.Report(value.Stage == "hash"
                ? "Hashing " + value.File + "... " + Fmt.ProgressBytes(value.BytesRead, value.BytesTotal)
                : "Scanning " + _label + " (" + value.TensorsDone.ToString() + "/" + value.TensorsTotal.ToString() + ")");
        }
    }

    /// <summary>
    /// File health and check 3 both inspect the same chat template. Keep the check 3 result.
    /// A text check 3 did not inspect stays on the health report, so a later part cannot disappear.
    /// </summary>
    private static void RemoveTemplateFindingsCoveredByCheck(ModelReport health, IReadOnlyList<TemplateText> templates)
    {
        if (health.PartPromptHits.Count == 0 || templates.Count == 0) return;
        var covered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in templates)
            if (!string.IsNullOrEmpty(t.Text)) covered.Add(t.Text);
        foreach (var (text, finding) in health.PartPromptHits)
        {
            if (!covered.Contains(text)) continue;
            health.Findings.RemoveAll(f => ReferenceEquals(f, finding));
        }
    }
}
