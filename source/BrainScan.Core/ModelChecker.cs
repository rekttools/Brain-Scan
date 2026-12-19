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
            var health = HealthScanner.Scan(scanPath, options.Scan, progress is null ? null : new ScanBridge(progress, OllamaNameIndex.ShortLabel(scanPath, nameIndex.Lookup(scanPath))), ct);

            var headers = new List<GgufFile>();
            var meta = new Dictionary<string, object?>(StringComparer.Ordinal);
            IReadOnlyList<string>? tokens = null;
            string? tokensHash = null;
            string? tokensNote = null;
            var readOpts = new GgufReadOptions { KeepTokenizer = true };
            foreach (var file in health.Files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var header = GgufFile.Read(file.Path, readOpts);
                    headers.Add(header);
                    foreach (var kv in header.Metadata)
                        meta.TryAdd(kv.Key, kv.Value);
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

            var report = new ModelCheckReport { Health = health, Notice = string.IsNullOrWhiteSpace(ollama?.Notice) ? null : ollama.Notice };
            var sent = new List<OllamaGenerateRequest>();
            report.Checks.Add(SettingsCheck.Run(ctx));
            ct.ThrowIfCancellationRequested();
            report.Checks.Add(TokenizerCheck.Run(ctx));
            ct.ThrowIfCancellationRequested();
            report.Checks.Add(TemplateCheck.Run(ctx));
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
            return report;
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
        public void Report(ScanProgress value) =>
            _progress.Report("Scanning " + _label + " (" + value.TensorsDone.ToString() + "/" + value.TensorsTotal.ToString() + ")");
    }
}
