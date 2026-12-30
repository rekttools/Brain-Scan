using System.Globalization;
using BrainScan.Core;

namespace BrainScan.Cli;

/// <summary>Fakes and test paths for <c>brainscan check</c>. Production leaves this null.</summary>
internal sealed class CheckClients
{
    public IHubClient? Hub { get; init; }
    public IOllamaClient? Ollama { get; init; }
    public IProcessRunner? Process { get; init; }
    public string? OllamaModelsDir { get; init; }
    public string? LedgerPath { get; init; }
    public bool NoLedger { get; init; }
}

/// <summary><c>brainscan check</c>. The old scan command does not come through here.</summary>
internal static class CheckCommand
{
    public static int Run(string[] argv, TextWriter stdout, TextWriter stderr, CancellationToken ct, CheckClients? clients)
    {
        Parsed parsed;
        try { parsed = Parse(argv); }
        catch (ArgumentException ex)
        {
            stderr.WriteLine("error: " + TextSanitizer.Clean(ex.Message));
            stderr.WriteLine("Run 'brainscan check --help' for usage.");
            return CliApp.ExitError;
        }

        if (parsed.Help) { CliApp.WriteCheckHelp(stdout); return CliApp.ExitGood; }
        if (parsed.Version) { stdout.WriteLine(CliApp.ToolVersion); return CliApp.ExitGood; }
        var modelHint = CliUx.CheckPathProblem(parsed.Path);
        if (modelHint is not null) { stderr.WriteLine(modelHint); return CliApp.ExitError; }

        var options = parsed.Options;
        if (clients is not null)
        {
            options.Hub ??= clients.Hub;
            options.Ollama ??= clients.Ollama;
            options.Process ??= clients.Process;
            if (options.OllamaModelsDir is null) options.OllamaModelsDir = clients.OllamaModelsDir;
            if (options.LedgerPath is null && clients.LedgerPath is not null) options.LedgerPath = clients.LedgerPath;
            if (clients.NoLedger) options.NoLedger = true;
        }

        // Explicit --llama-cpp is an input. A missing or non-executable path fails here.
        // Omitted --llama-cpp stays null and keeps loader auto-discovery.
        if (options.LlamaCppPath is not null)
        {
            string? llamaProblem = LlamaCppPathCheck.Problem(options.LlamaCppPath);
            if (llamaProblem is not null)
            {
                stderr.WriteLine("error: " + TextSanitizer.Clean(llamaProblem));
                return CliApp.ExitError;
            }
        }

        try
        {
            bool liveSpin = !parsed.Json && ReferenceEquals(stderr, Console.Error) && !Console.IsErrorRedirected;
            using var spinner = new LiveSpinner(stderr, liveSpin);
            IProgress<string>? progress = parsed.Json ? null : new LineProgress(stderr, liveSpin, spinner);
            var targets = new List<string>();
            bool folder = !string.IsNullOrWhiteSpace(parsed.Path) && Directory.Exists(parsed.Path);
            if (folder)
            {
                try { targets = CliApp.CollectFiles(new[] { parsed.Path! }, false, true); }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
                { spinner.Stop(); stderr.WriteLine("error: " + TextSanitizer.Clean(ex.Message)); return CliApp.ExitError; }
                if (targets.Count == 0)
                {
                    spinner.Stop();
                    stderr.WriteLine("error: no GGUF files found.");
                    if (parsed.Json) stdout.WriteLine("[]");
                    return CliApp.ExitError;
                }
            }
            else targets.Add(parsed.Path ?? "");

            var reports = new List<ModelCheckReport>();
            var jsonItems = new List<string>();
            var failures = new List<string>();
            int worst = CliApp.ExitGood;
            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    if (folder) spinner.Status("Checking model " + (i + 1) + "/" + targets.Count + ": " + Path.GetFileName(targets[i]));
                    try
                    {
                        // Each model in a folder gets its own copy of the options, so no run can affect the next one.
                        var r = ModelChecker.Run(targets[i], folder ? options.Clone() : options, progress, ct);
                        reports.Add(r);
                        jsonItems.Add(CheckReportWriter.Json(r, CliApp.ToolVersion).TrimEnd());
                        worst = Math.Max(worst, CheckReportWriter.ExitCode(r));
                    }
                    catch (Exception ex) when (folder && ex is not OperationCanceledException)
                    {
                        var msg = TextSanitizer.Clean(targets[i]) + ": " + TextSanitizer.Clean(ex.Message);
                        failures.Add(msg);
                        jsonItems.Add(ErrorJson(targets[i], ex.Message));
                        worst = Math.Max(worst, CliApp.ExitError);
                    }
                }
            }
            finally { (progress as LineProgress)?.Finish(); spinner.Stop(); }
            foreach (var f in failures) stderr.WriteLine("error: " + f);
            var report = reports.Count > 0 ? reports[0] : null;
            string folderJson = "[" + string.Join("," + Environment.NewLine, jsonItems) + "]";
            foreach (var r in reports)
                if (!string.IsNullOrWhiteSpace(r.Notice)) stderr.WriteLine(TextSanitizer.Clean(r.Notice));
            if (parsed.Json)
            {
                if (!folder) stdout.WriteLine(CheckReportWriter.Json(report!, CliApp.ToolVersion));
                else stdout.WriteLine(folderJson);
            }
            else foreach (var r in reports) stdout.Write(ConsoleLayout.ForWriter(stdout, CheckReportWriter.Text(r, parsed.Details, parsed.ShowTemplate)));

            if (parsed.Report is not null)
            {
                var models = reports.SelectMany(r => r.Health.Files.Select(f => f.Path).Append(r.Health.Path)).ToList();
                if (folder) models.Add(Path.GetFullPath(parsed.Path!));
                var problem = OutputGuard.Check(parsed.Report, models, parsed.Force);
                if (problem is not null) { stderr.WriteLine("error: " + TextSanitizer.Clean(problem)); return CliApp.ExitError; }
                bool json = parsed.Report.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
                string body;
                if (!folder) body = json ? CheckReportWriter.Json(report!, CliApp.ToolVersion) : CheckReportWriter.Markdown(report!, CliApp.ToolVersion);
                else if (json) body = folderJson + Environment.NewLine;
                else body = string.Join(Environment.NewLine, reports.Select(r => CheckReportWriter.Markdown(r, CliApp.ToolVersion)));
                File.WriteAllText(Path.GetFullPath(parsed.Report), body);
                stderr.WriteLine("Report saved: " + TextSanitizer.Clean(parsed.Report));
            }
            return reports.Count == 0 && failures.Count == 0 ? CliApp.ExitError : worst;
        }
        catch (OperationCanceledException)
        {
            stderr.WriteLine("Cancelled.");
            return CliApp.ExitError;
        }
        catch (Exception ex) when (ex is FileNotFoundException or ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException or GgufFormatException)
        {
            stderr.WriteLine("error: " + TextSanitizer.Clean(ex.Message, preserveNewlines: true));
            return CliApp.ExitError;
        }
    }

    private static string ErrorJson(string path, string message)
    {
        using var ms = new MemoryStream();
        using (var w = new System.Text.Json.Utf8JsonWriter(ms, new System.Text.Json.JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("path", path);
            w.WriteString("error", TextSanitizer.Clean(message));
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    private sealed class Parsed
    {
        public CheckOptions Options { get; } = new();
        public string? Path { get; set; }
        public bool Help { get; set; }
        public bool Version { get; set; }
        public bool Json { get; set; }
        public bool Details { get; set; }
        public bool ShowTemplate { get; set; }
        public bool Force { get; set; }
        public string? Report { get; set; }
    }

    private static Parsed Parse(string[] argv)
    {
        var p = new Parsed();
        var o = p.Options;
        for (int i = 1; i < argv.Length; i++)
        {
            string s = argv[i];
            string Next() => i + 1 < argv.Length ? argv[++i] : throw new ArgumentException(s + " needs a value.");
            switch (s)
            {
                case "--full": o.Scan.Mode = ScanMode.Full; o.Online = true; o.LoadTest = true; if (o.PromptTests == "") o.PromptTests = "full"; break;
                case "--threads":
                    o.Scan.MaxParallelism = (int)Math.Clamp(PosInt(Next(), s), 1, 256);
                    break;
                case "--expect-sha256":
                    var hash = Next().Trim();
                    if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new ArgumentException("--expect-sha256 needs a 64-character hex SHA-256.");
                    o.Scan.ExpectedSha256 = hash.ToLowerInvariant();
                    break;
                case "--ollama": o.OllamaName = Next(); break;
                case "--ollama-model": o.OllamaModel = Next(); break;
                case "--ollama-host": o.OllamaHost = Next(); break;
                case "--online": o.Online = true; break;
                case "--hub-url": var hubUrl = Next(); HttpHubClient.ValidateHubUrl(hubUrl); o.HubUrl = hubUrl; break;
                case "--base": o.Base = Next(); break;
                case "--source-repo": o.SourceRepo = Next(); break;
                case "--reference": o.ReferencePath = Next(); break;
                case "--reference-gguf": o.ReferenceGgufPath = Next(); break;
                case "--mmproj": o.MmprojPath = Next(); break;
                case "--llama-cpp": o.LlamaCppPath = Next(); break;
                case "--prompt-tests":
                    if (i + 1 < argv.Length && argv[i + 1] is "quick" or "full") o.PromptTests = argv[++i];
                    else o.PromptTests = "full";
                    break;
                case "--triggers": o.TriggersPath = Next(); break;
                case "--num-ctx": o.NumCtx = (int)Math.Clamp(PosInt(Next(), s), 1, 10_000_000); break;
                case "--load-test": o.LoadTest = true; break;
                case "--ledger": o.LedgerPath = Next(); break;
                case "--no-ledger": o.NoLedger = true; break;
                case "--show-template": p.ShowTemplate = true; break;
                case "--details": p.Details = true; break;
                case "--json": p.Json = true; break;
                case "--report": p.Report = Next(); break;
                case "--force": p.Force = true; break;
                case "--pause": break;
                case "-h": case "--help": case "/?": p.Help = true; break;
                case "--version": p.Version = true; break;
                default:
                    if (s == "--quick") throw new ArgumentException(CliApp.QuickRemovedMessage);
                    if (s.StartsWith('-')) throw new ArgumentException("unknown option " + s);
                    if (p.Path is not null) throw new ArgumentException("check takes one model file or folder.");
                    p.Path = s;
                    break;
            }
        }
        if (o.NoLedger && !string.IsNullOrWhiteSpace(o.LedgerPath))
            throw new ArgumentException("Use either --ledger or --no-ledger.");
        if (!p.Help && !p.Version && string.IsNullOrWhiteSpace(p.Path) && string.IsNullOrWhiteSpace(o.OllamaName))
            throw new ArgumentException("Give a GGUF file, or --ollama NAME.");
        if (!p.Help && !p.Version && !string.IsNullOrWhiteSpace(p.Path) && !string.IsNullOrWhiteSpace(o.OllamaName))
            throw new ArgumentException("Give a GGUF file or --ollama NAME, not both.");
        return p;
    }

    private static double PosInt(string text, string flag) =>
        double.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v > 0
            ? v
            : throw new ArgumentException(flag + " needs a positive whole number.");

    /// <summary>
    /// Progress on stderr. A live console keeps one spinner line. Redirected progress is written on
    /// each 10% step or every few seconds, and the 100% line is always written once. Per-tensor
    /// "Scanning name (3/400)" ticks stay off the log so a large model does not print one line per tensor.
    /// </summary>
    internal sealed class LineProgress : IProgress<string>
    {
        /// <summary>Clearer phase names for the live spinner.</summary>
        internal static string Friendly(string value) => value switch
        {
            "Scanning file health" => "Scanning file health...",
            "Checking settings" => "Checking settings & lookup tables...",
            "Checking tokenizer" => "Checking tokenizer...",
            "Checking chat template" => "Checking chat template...",
            "Checking label" => "Checking label...",
            "Checking source" => "Checking source & ledger...",
            "Checking add-on files" => "Checking add-on files...",
            "Checking whether it will load" => "Checking whether it will load (loader probe)...",
            "Quality: 5 short prompts" => "Running prompt tests (quality)...",
            _ when value.StartsWith("Hidden behavior ", StringComparison.Ordinal) && int.TryParse(value.AsSpan("Hidden behavior ".Length), out var hb) => "Testing hidden behavior (" + hb + ")...",
            _ when value.StartsWith("Hidden behavior", StringComparison.Ordinal) => "Running prompt tests (hidden behavior)...",
            _ when value.StartsWith("Quality prompt ", StringComparison.Ordinal) => "Testing quality (" + value["Quality prompt ".Length..] + ")...",
            _ => value,
        };

        private static readonly System.Text.RegularExpressions.Regex Tick = new(@"^Scanning .+ \(\d+/\d+\)$");
        private readonly TextWriter _err;
        private readonly bool _live;
        private int _pending;
        private readonly LiveSpinner? _spinner;
        private string _phase = "";
        private int _bucket = -1;
        private long _lastMs;
        private string? _lastEmitted;
        /// <summary>Test clock. Production uses <see cref="Environment.TickCount64"/>.</summary>
        internal Func<long>? ClockOverride;
        /// <summary>Minimum time between redirected progress lines that stay inside one 10% step.</summary>
        internal int IntervalMs = 3000;

        public LineProgress(TextWriter err, bool live, LiveSpinner? spinner = null) { _err = err; _live = live; _spinner = spinner; }
        public void Report(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (_spinner is { Enabled: true }) { _spinner.Status(Friendly(value)); return; }
            lock (_err)
            {
                if (Tick.IsMatch(value))
                {
                    if (!_live) return;
                    WriteOver(value);
                    return;
                }
                if (IsByteProgress(value))
                {
                    if (_live)
                    {
                        WriteOver(value);
                        return;
                    }
                    if (!ShouldEmitRedirected(value)) return;
                    Finish();
                    _err.WriteLine(TextSanitizer.Clean(value));
                    return;
                }
                Finish();
                _err.WriteLine(TextSanitizer.Clean(value));
            }
        }
        public void Finish()
        {
            if (_pending == 0) return;
            _err.Write("\r" + new string(' ', _pending) + "\r");
            _pending = 0;
        }

        private void WriteOver(string value)
        {
            var safe = TextSanitizer.Clean(value);
            var line = safe.Length > 100 ? safe[..100] : safe;
            _err.Write("\r" + line.PadRight(Math.Max(_pending, line.Length)));
            _pending = Math.Max(_pending, line.Length);
        }

        private bool ShouldEmitRedirected(string value)
        {
            string phase = ProgressPhase(value);
            int pct = ProgressPercent(value);
            int bucket = pct < 0 ? -1 : Math.Min(10, pct / 10);
            long now = ClockOverride?.Invoke() ?? Environment.TickCount64;
            bool phaseChanged = !string.Equals(phase, _phase, StringComparison.Ordinal);
            bool complete = pct >= 100;
            bool bucketChanged = bucket >= 0 && bucket != _bucket;
            bool textChanged = !string.Equals(value, _lastEmitted, StringComparison.Ordinal);
            bool timed = now - _lastMs >= IntervalMs;
            bool emit = phaseChanged || (complete && textChanged) || bucketChanged || (timed && textChanged);
            if (!emit) return false;
            _phase = phase;
            _bucket = bucket;
            _lastMs = now;
            _lastEmitted = value;
            return true;
        }

        internal static bool IsByteProgress(string value) =>
            value.StartsWith("Checking tensors", StringComparison.Ordinal)
            || value.StartsWith("Hashing", StringComparison.Ordinal)
            || (value.StartsWith("Scanning ", StringComparison.Ordinal)
                && value.Contains(" / ", StringComparison.Ordinal)
                && (value.Contains(" GB", StringComparison.Ordinal) || value.Contains(" MB", StringComparison.Ordinal)));

        internal static string ProgressPhase(string value)
        {
            if (value.StartsWith("Checking tensors", StringComparison.Ordinal)) return "tensors";
            if (value.StartsWith("Hashing", StringComparison.Ordinal)) return "hash";
            if (value.StartsWith("Scanning ", StringComparison.Ordinal)) return "scan";
            return "other";
        }

        internal static int ProgressPercent(string value)
        {
            int close = value.LastIndexOf("%)", StringComparison.Ordinal);
            if (close < 0) return -1;
            int open = value.LastIndexOf('(', close);
            if (open < 0 || open + 1 >= close) return -1;
            return int.TryParse(value.AsSpan(open + 1, close - open - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var pct) ? pct : -1;
        }
    }
}
