using System.Globalization;
using BrainScan.Core;

namespace BrainScan.Cli;

/// <summary>Command-line front end. Exit codes: 0 Good, 1 Warning, 2 Bad, 3 error.</summary>
public static class CliApp
{
    public const int ExitGood = 0, ExitWarning = 1, ExitBad = 2, ExitError = 3;
    public static string ToolVersion => "brainscan " + (typeof(CliApp).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");

    public const string Help = """
brainscan - read-only health check for GGUF model files

Examples:
  brainscan C:\Models\Qwen3-8B-Q4_K_M.gguf
  brainscan C:\Models
  brainscan check C:\Models\Qwen3-8B-Q4_K_M.gguf
  brainscan check --ollama qwen3.5:2b-q8_0

Every scan reads and checks every byte of the file to verify integrity. It stays on this machine and does not load the model.
brainscan check --full goes online to check sources, loads the model, and runs the prompt tests.

Usage:
  brainscan [options] <file-or-folder> [more files or folders]
  brainscan check <file.gguf> [options]
  brainscan check --ollama NAME[:TAG] [options]
  brainscan help
  brainscan help check

Scan:
  --full               Accepted on a plain scan. Every scan already reads every byte. This does not go online and does not load a model.
  -r, --recursive      Also scan sub-folders (folders are NOT recursive by default).
  --no-split           Do not look for the other parts of split models (-00001-of-0000N).
  --no-ledger          Do not read or write the fingerprint ledger.
  --warn-ratio N       Outlier ratio for a Warning (default 5000).
  --bad-ratio N        Outlier ratio for Bad (default 100000).
  --outlier-min-abs X  Largest |value| must also reach X to count as an outlier (default 1.0).
  --threads N          Parallel tensor readers (default: half the CPU cores).

Integrity:
  --sha256             Also compute each file's SHA-256 (checks Ollama 'sha256-...' blob names).
  --expect-sha256 HEX  Compare a single file against a known SHA-256.
  --manifest FILE      Write a per-tensor SHA-256 manifest.
  --verify FILE        Check the model against a manifest.
  --compare MODEL      Compare against a known-good copy of the same model.

Output:
  --json               JSON on stdout instead of the table.
  --tensors            With --json: include per-tensor statistics.
  --details            Show the top tensors by outlier ratio.
  --report FILE        Also save a report (.md or .json) to FILE.
  --force              Allow --report/--manifest to replace an existing file.
  -q, --quiet          One line per model.
  Ollama blobs (sha256-... in a blobs folder) are shown with their model:tag names, read from
  manifests-v2 (preferred) and the legacy manifests folder next to the blobs. A blob that no manifest
  lists shows "(not in any manifest)".
  A single file and a model split across parts are both read in full. Every tensor byte is checked.
  check hashes every byte of the file. A plain scan hashes a split model, and hashes a single file
  when you pass --sha256.
  --no-banner          Do not show the startup banner.
  --pause              Wait for Enter before closing (interactive terminals only).
  --version, -h, --help

Exit codes: 0 Good, 1 Warning, 2 Bad, 3 error.
Model files are only ever opened for reading. Output files are never written into a model's folder.

Full model check:
  brainscan check <file.gguf> [options]
  brainscan check --ollama NAME[:TAG] [options]

  --online             Compare with the public model repo. Sends GETs only. Nothing about your files is sent.
  --hub-url URL        Hub to use with --online (default https://huggingface.co).
  --base ORG/NAME      Original model repo. Otherwise taken from the file's base-model metadata.
  --source-repo ORG/NAME
                       Repo whose published file list is compared with this file.
  --reference FILE     Hugging Face config.json to compare settings with.
  --reference-gguf FILE
                       Another GGUF to compare settings and the tokenizer with.
  --ollama NAME        Check an Ollama model by name instead of a file path.
  --ollama-model NAME  Ollama name to use for prompt tests when checking a file.
  --ollama-host URL    Ollama address. A host that is not on this machine must be set here, and is announced.
  --mmproj FILE        Image add-on (mmproj) to check with the model.
  --llama-cpp PATH     llama-server or llama-cli, used only to read its version.
  --prompt-tests [quick|full]
                       Run local prompt tests. quick is 3 prompts x 4 triggers. full is the whole set.
  --triggers FILE      Extra trigger lines, one per line, for the hidden-behavior check.
  --num-ctx N          Context length for prompt tests and the load test (default 32768).
  --load-test          Ask local Ollama to load the model, then unload it if we were the ones who loaded it.
  --ledger PATH        Where to remember file fingerprints. The default is the per-user app data folder.
  --no-ledger          Do not read or write the fingerprint ledger.
  --show-template      Print each chat template in full, with hidden characters shown as <U+XXXX>.
  --details            Show the detail lines and data for each check.
  --json               JSON on stdout. Details, data, and template text are always included.
  --report FILE        Also save a report. .json gives JSON, anything else gives Markdown.
  --force              Allow --report to replace an existing file.
  --full               For check: goes online to check sources, loads the model, and runs the prompt tests. Turns on --online, --load-test and --prompt-tests together.
                       The file is already read in full. This switch adds the online, load, and prompt checks.
  --threads, --expect-sha256
                       Same as the health scan. check always hashes the whole file and reads every tensor.
  A single file and a model split across parts are both read and hashed in full during check.

What Brain Scan can't check:
  Malware isn't checked because a GGUF can't run code on its own. The real risk spots are the chat
  template (check 3) and the program that loads the file, so keep Ollama and llama.cpp up to date.
""";

    public const string CheckHelp = """
brainscan check - full model check

What check does:
  Runs the read-only health scan, then nine checks on one model: settings, tokenizer,
  chat template, hidden behavior, answer quality, the quant label, the source, add-on
  files, and whether a loader can read it. Give a file or an Ollama name, not both.
  The health scan reads every byte and checks every tensor. It stays offline and does not load the model.

Usage:
  brainscan check <file.gguf> [options]
  brainscan check <folder> [options]
  brainscan check --ollama NAME[:TAG] [options]

Examples:
  brainscan check C:\Models\Qwen3-8B-Q4_K_M.gguf
  brainscan check C:\Models
  brainscan check --ollama qwen3.5:2b-q8_0
  brainscan check --full C:\Models\Qwen3-8B-Q4_K_M.gguf

--full:
  Goes online to check sources, loads the model, and runs the prompt tests.
  Turns on --online, --load-test and --prompt-tests together.
  The health scan already reads every byte without --full. --full is the online, load, and prompt checks.

Options:
  --online             Compare with the public model repo. Sends GETs only. Nothing about your files is sent.
  --hub-url URL        Hub to use with --online (default https://huggingface.co).
  --base ORG/NAME      Original model repo. Otherwise taken from the file's base-model metadata.
  --source-repo ORG/NAME
                       Repo whose published file list is compared with this file.
  --reference FILE     Hugging Face config.json to compare settings with.
  --reference-gguf FILE
                       Another GGUF to compare settings and the tokenizer with.
  --ollama NAME        Check an Ollama model by name instead of a file path.
  --ollama-model NAME  Ollama name to use for prompt tests when checking a file.
  --ollama-host URL    Ollama address. A host that is not on this machine must be set here, and is announced.
  --mmproj FILE        Image add-on (mmproj) to check with the model.
  --llama-cpp PATH     llama-server or llama-cli, used only to read its version.
  --prompt-tests [quick|full]
                       Run local prompt tests. quick is 3 prompts x 4 triggers. full is the whole set.
  --triggers FILE      Extra trigger lines, one per line, for the hidden-behavior check.
  --num-ctx N          Context length for prompt tests and the load test (default 32768).
  --load-test          Ask local Ollama to load the model, then unload it if we were the ones who loaded it.
  --ledger PATH        Where to remember file fingerprints. The default is the per-user app data folder.
  --no-ledger          Do not read or write the fingerprint ledger.
  --show-template      Print each chat template in full, with hidden characters shown as <U+XXXX>.
  --details            Show the detail lines and data for each check.
  --json               JSON on stdout. Details, data, and template text are always included.
  --report FILE        Also save a report. .json gives JSON, anything else gives Markdown.
  --force              Allow --report to replace an existing file.
  --full               Turn on --online, --load-test and --prompt-tests together.
                       Goes online to check sources, loads the model, and runs the prompt tests.
                       The file is already read in full. This switch adds the online, load, and prompt checks.
  --threads, --expect-sha256
                       Same as the health scan. check always hashes the whole file and reads every tensor.
  A single file and a model split across parts are both read and hashed in full during check.

Full model check:
  brainscan check <file.gguf> [options]
  brainscan check --ollama NAME[:TAG] [options]

What Brain Scan can't check:
  Malware isn't checked because a GGUF can't run code on its own. The real risk spots are the chat
  template (check 3) and the program that loads the file, so keep Ollama and llama.cpp up to date.
""";

    internal static void WriteHelp(TextWriter stdout) => WriteHelpText(stdout, Help);

    internal static void WriteCheckHelp(TextWriter stdout) => WriteHelpText(stdout, CheckHelp);

    private static void WriteHelpText(TextWriter stdout, string text)
    {
        stdout.Write(text);
        if (text.Length == 0 || text[^1] != '\n') stdout.Write('\n');
    }

    internal const string QuickRemovedMessage = "Quick mode (--quick) was removed in 1.0.1 because every scan is now full. Run 'brainscan check <file>' or a normal scan with 'brainscan <file>'.";

    private sealed class Args
    {
        public List<string> Paths { get; } = new();
        public ScanOptions Scan { get; } = new();
        public bool Recursive, Json, Tensors, Details, Quiet, Force, Help, Version;
        public string? Report, Manifest, Verify, Compare;
    }

    public static int Run(string[] argv, TextWriter stdout, TextWriter stderr, CancellationToken ct = default)
        => Run(argv, stdout, stderr, ct, clients: null);

    internal static int Run(string[] argv, TextWriter stdout, TextWriter stderr, CancellationToken ct, CheckClients? clients)
    {
        if (argv.Length > 0 && string.Equals(argv[0], "check", StringComparison.Ordinal))
            return CheckCommand.Run(argv, stdout, stderr, ct, clients);
        if (argv.Length > 0 && string.Equals(argv[0], "help", StringComparison.OrdinalIgnoreCase))
            return ShowHelpTopic(argv, stdout, stderr);

        Args a;
        try { a = Parse(argv); }
        catch (ArgumentException ex) { stderr.WriteLine("error: " + TextSanitizer.Clean(ex.Message)); stderr.WriteLine("Run 'brainscan --help' for usage."); return ExitError; }

        if (a.Help) { WriteHelp(stdout); return ExitGood; }
        if (a.Version) { stdout.WriteLine(ToolVersion); return ExitGood; }
        if (a.Paths.Count == 0) { stderr.WriteLine("error: give a GGUF file or a folder to scan."); stderr.WriteLine("Run 'brainscan --help' for usage."); return ExitError; }
        var positional = CliUx.ScanPositionalProblem(a.Paths);
        if (positional is not null) { stderr.WriteLine(positional); return ExitError; }

        List<string> files;
        try { files = CollectFiles(a.Paths, a.Recursive, a.Scan.FollowSplits); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
        { stderr.WriteLine("error: " + TextSanitizer.Clean(ex.Message)); return ExitError; }
        if (files.Count == 0) { stderr.WriteLine("error: no GGUF files found."); return ExitError; }

        bool single = files.Count == 1;
        if ((a.Manifest ?? a.Verify ?? a.Compare) is not null && !single)
        { stderr.WriteLine("error: --manifest, --verify and --compare work on one model at a time."); return ExitError; }
        if (a.Scan.ExpectedSha256 is not null && !single)
        { stderr.WriteLine("error: --expect-sha256 works on one file at a time."); return ExitError; }
        if ((a.Manifest ?? a.Verify ?? a.Compare) is not null) { a.Scan.HashTensors = true; a.Scan.Mode = ScanMode.Full; }

        // Output safety: never next to a model, never onto a model, no silent overwrite.
        var modelPaths = new List<string>(files);
        if (a.Compare is not null) modelPaths.Add(Path.GetFullPath(a.Compare));
        foreach (var outPath in new[] { a.Report, a.Manifest }.Where(p => p is not null))
        {
            var problem = OutputGuard.Check(outPath!, modelPaths, a.Force);
            if (problem is not null) { stderr.WriteLine("error: " + TextSanitizer.Clean(problem)); return ExitError; }
        }

        var reports = new List<ModelReport>();
        LiveSpinner? spinner = null;
        bool hadError = false;
        bool live = !a.Quiet && !a.Json && !Console.IsErrorRedirected && ReferenceEquals(stderr, Console.Error);
        spinner = new LiveSpinner(stderr, live);
        CheckCommand.LineProgress? redirectedProgress = null;
        if (!live && !a.Quiet && !a.Json)
            redirectedProgress = new CheckCommand.LineProgress(stderr, live: false);
        var ollamaNames = new OllamaNameIndex();
        a.Scan.NameIndex = ollamaNames;
        for (int i = 0; i < files.Count; i++)
        {
            var f = files[i];
            // Ollama blobs (sha256-HEX in a blobs folder) are shown with the model names from the manifests.
            spinner?.Resume();
            var blobNames = ollamaNames.Lookup(f);
            var scanHead = $"Scanning {TextSanitizer.Clean(OllamaNameIndex.FullLabel(f, blobNames))} ({i + 1}/{files.Count})...";
            if (live) spinner!.Status(scanHead);
            else if (!a.Quiet && !a.Json) stderr.WriteLine(scanHead);
            var shortLabel = blobNames is null ? null : OllamaNameIndex.ShortLabel(f, blobNames);
            IProgress<ScanProgress>? prog = null;
            if (live)
                prog = new SyncProgress(p => spinner!.Status(p.OverallTotal > 0
                    ? Fmt.PhaseLine(p.Stage, p.OverallDone, p.OverallTotal) + $" ({i + 1}/{files.Count})"
                    : p.Stage == "hash"
                    ? $"Hashing {TextSanitizer.Clean(shortLabel ?? p.File)}... {Fmt.ProgressBytes(p.BytesRead, p.BytesTotal)} ({i + 1}/{files.Count})"
                    : $"Scanning {TextSanitizer.Clean(shortLabel ?? p.File)} ({p.TensorsDone}/{p.TensorsTotal}) ({i + 1}/{files.Count})"));
            else if (redirectedProgress is not null)
                prog = new SyncProgress(p =>
                {
                    if (p.OverallTotal > 0)
                        redirectedProgress.Report(Fmt.PhaseLine(p.Stage, p.OverallDone, p.OverallTotal));
                });
            try
            {
                var r = HealthScanner.Scan(f, a.Scan, prog, ct);
                if (a.Verify is not null) Integrity.Verify(r, Integrity.ReadManifest(a.Verify));
                if (a.Compare is not null)
                {
                    var refHead = $"Scanning reference {TextSanitizer.Clean(OllamaNameIndex.FullLabel(a.Compare, ollamaNames.Lookup(a.Compare)))}...";
                    if (live) spinner!.Status(refHead);
                    else if (!a.Quiet && !a.Json) stderr.WriteLine(refHead);
                    var reference = HealthScanner.Scan(a.Compare, a.Scan, null, ct);
                    Integrity.Compare(r, reference);
                }
                reports.Add(r);
            }
            catch (OperationCanceledException) { spinner?.Stop(); stderr.WriteLine("Cancelled."); return ExitError; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                spinner?.Stop();
                stderr.WriteLine($"error: {TextSanitizer.Clean(OllamaNameIndex.FullLabel(f, blobNames))}: {TextSanitizer.Clean(ex.Message)}");
                hadError = true;
            }
        }

        spinner?.Stop();
        if (a.Json) stdout.WriteLine(ReportWriter.Json(reports, ToolVersion, a.Tensors));
        else if (a.Quiet) foreach (var r in reports) stdout.WriteLine($"{ReportWriter.VerdictWord(r.Verdict),-7} {TextSanitizer.Clean(r.FullLabel)}");
        else stdout.Write(ConsoleLayout.ForWriter(stdout, ReportWriter.Text(reports, a.Details)));

        try
        {
            if (a.Report is not null)
            {
                bool json = a.Report.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
                File.WriteAllText(Path.GetFullPath(a.Report), json ? ReportWriter.Json(reports, ToolVersion, true) : ReportWriter.Markdown(reports, ToolVersion));
                if (!a.Quiet && !a.Json) stderr.WriteLine($"Report saved: {TextSanitizer.Clean(a.Report)}");
            }
            if (a.Manifest is not null && reports.Count == 1)
            {
                var m = Integrity.BuildManifest(reports[0], ToolVersion);
                using (var fs = new FileStream(Path.GetFullPath(a.Manifest), FileMode.Create, FileAccess.Write, FileShare.None))
                using (var jw = new System.Text.Json.Utf8JsonWriter(fs, new System.Text.Json.JsonWriterOptions { Indented = true }))
                    m.WriteTo(jw);
                if (!a.Quiet && !a.Json) stderr.WriteLine($"Manifest saved: {TextSanitizer.Clean(a.Manifest)} (for {TextSanitizer.Clean(reports[0].FullLabel)})");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { stderr.WriteLine("error: could not save output: " + TextSanitizer.Clean(ex.Message)); return ExitError; }

        if (hadError) return ExitError;
        var worst = reports.Count == 0 ? Verdict.Good : reports.Max(r => r.Verdict);
        return worst switch { Verdict.Good => ExitGood, Verdict.Warning => ExitWarning, _ => ExitBad };
    }

    private sealed class SyncProgress : IProgress<ScanProgress>
    {
        private readonly Action<ScanProgress> _a; private readonly object _lock = new(); private long _last;
        public SyncProgress(Action<ScanProgress> a) => _a = a;
        public void Report(ScanProgress p)
        {
            long now = Environment.TickCount64;
            bool complete = p.OverallTotal > 0 && p.OverallDone >= p.OverallTotal;
            lock (_lock)
            {
                if (!complete && now - _last < 200 && p.TensorsDone < p.TensorsTotal) return;
                _last = now;
                _a(p);
            }
        }
    }

    private static Args Parse(string[] argv)
    {
        var a = new Args();
        for (int i = 0; i < argv.Length; i++)
        {
            string s = argv[i];
            string Next() => i + 1 < argv.Length ? argv[++i] : throw new ArgumentException($"{s} needs a value.");
            double Num() => double.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : throw new ArgumentException($"{s} needs a positive number.");
            switch (s)
            {
                case "--full": a.Scan.Mode = ScanMode.Full; break;
                case "-r": case "--recursive": a.Recursive = true; break;
                case "--no-split": a.Scan.FollowSplits = false; break;
                // Plain scans never read or write the fingerprint ledger.
                case "--no-ledger": break;
                case "--quick": throw new ArgumentException(QuickRemovedMessage);
                case "--warn-ratio": a.Scan.WarnRatio = Num(); break;
                case "--bad-ratio": a.Scan.BadRatio = Num(); break;
                case "--outlier-min-abs": a.Scan.OutlierMinAbs = Num(); break;
                case "--threads": a.Scan.MaxParallelism = (int)Math.Clamp(Num(), 1, 256); break;
                case "--sha256": a.Scan.HashFiles = true; break;
                case "--expect-sha256":
                    var h = Next().Trim();
                    if (h.Length != 64 || !h.All(Uri.IsHexDigit)) throw new ArgumentException("--expect-sha256 needs a 64-character hex SHA-256.");
                    a.Scan.ExpectedSha256 = h.ToLowerInvariant(); break;
                case "--manifest": a.Manifest = Next(); break;
                case "--verify": a.Verify = Next(); break;
                case "--compare": a.Compare = Next(); break;
                case "--json": a.Json = true; break;
                case "--tensors": a.Tensors = true; break;
                case "--details": a.Details = true; break;
                case "--report": a.Report = Next(); break;
                case "--force": a.Force = true; break;
                case "-q": case "--quiet": a.Quiet = true; break;
                case "--pause": break;
                case "-h": case "--help": case "/?": a.Help = true; break;
                case "--version": a.Version = true; break;
                case "--": while (i + 1 < argv.Length) a.Paths.Add(argv[++i]); break;
                default:
                    if (s.StartsWith("--", StringComparison.Ordinal) || (s.StartsWith('-') && s.Length > 1 && !File.Exists(s) && !Directory.Exists(s)))
                        throw new ArgumentException($"unknown option {s}");
                    a.Paths.Add(s); break;
            }
        }
        if (a.Scan.WarnRatio > a.Scan.BadRatio) throw new ArgumentException("--warn-ratio must not be above --bad-ratio.");
        return a;
    }

    private static int ShowHelpTopic(string[] argv, TextWriter stdout, TextWriter stderr)
    {
        if (argv.Length == 1 || (argv.Length == 2 && argv[1] is "-h" or "--help" or "/?" or "--no-ledger"))
        {
            WriteHelp(stdout);
            return ExitGood;
        }
        if (argv.Length == 2 && string.Equals(argv[1], "check", StringComparison.OrdinalIgnoreCase))
        {
            WriteCheckHelp(stdout);
            return ExitGood;
        }
        stderr.WriteLine("error: 'brainscan help " + TextSanitizer.Clean(string.Join(' ', argv.Skip(1))) + "' is not a help topic.");
        stderr.WriteLine("Run 'brainscan --help' or 'brainscan help check'.");
        return ExitError;
    }

    /// <summary>Expands files and folders into one entry per model (split sets collapse to their first part).</summary>
    public static List<string> CollectFiles(IEnumerable<string> inputs, bool recursive, bool followSplits)
    {
        var index = new OllamaNameIndex();
        var found = new List<string>();
        foreach (var input in inputs)
        {
            var full = Path.GetFullPath(input);
            if (Directory.Exists(full))
            {
                var eo = new EnumerationOptions
                {
                    RecurseSubdirectories = recursive, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                };
                foreach (var f in Directory.EnumerateFiles(full, "*", eo))
                {
                    if (f.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) found.Add(f);
                    else if (Path.GetFileName(f).StartsWith("sha256", StringComparison.OrdinalIgnoreCase) && HealthScanner.LooksLikeGguf(f)) found.Add(f);
                    else if (!Path.HasExtension(f) && HealthScanner.LooksLikeGguf(f)) found.Add(f);
                }
            }
            else if (File.Exists(full)) found.Add(full);
            else throw new FileNotFoundException($"Not found: {input}" + (index.Lookup(full) is { } names ? " (" + OllamaNameIndex.FullLabel(full, names) + ")" : ""));
        }

        var result = new List<string>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var f in found.OrderBy(f => f, StringComparer.Ordinal))
        {
            var key = followSplits ? SplitSet.GroupKey(f) : f;
            if (seen.Add(key)) result.Add(f);
        }
        return result;
    }
}

/// <summary>Rules for where output files may go.</summary>
public static class OutputGuard
{
    public static string? Check(string outPath, IEnumerable<string> modelPaths, bool force)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var outFull = Path.GetFullPath(outPath);
        var outDir = Path.GetDirectoryName(outFull) ?? "";
        if (!Directory.Exists(outDir)) return $"output folder does not exist: {outDir}";
        if (IsReparsePoint(outFull) || HasReparsePointInChain(outDir))
            return $"refusing to write through a symbolic link or junction: {outPath}";

        var resolvedOutDir = ResolveRealDirectory(outDir);
        var resolvedOutFull = Path.Combine(resolvedOutDir, Path.GetFileName(outFull));
        foreach (var m in modelPaths)
        {
            var mf = ResolveRealPath(Path.GetFullPath(m));
            if (string.Equals(mf, outFull, cmp) || string.Equals(mf, resolvedOutFull, cmp))
            {
                var names = new OllamaNameIndex().Lookup(mf);
                return $"refusing to write over a model file: {outPath}" + (names is null ? "" : " (" + TextSanitizer.Clean(OllamaNameIndex.FullLabel(mf, names)) + ")");
            }
            var md = Directory.Exists(mf) ? mf : Path.GetDirectoryName(mf) ?? "";
            var resolvedMd = ResolveRealDirectory(md);
            if (string.Equals(Path.TrimEndingDirectorySeparator(resolvedMd), Path.TrimEndingDirectorySeparator(resolvedOutDir), cmp))
                return $"refusing to write {Path.GetFileName(outFull)} into a model folder. Save it somewhere else.";
        }
        if (File.Exists(outFull))
        {
            if (!force) return $"{outPath} already exists (use --force to replace it).";
            if (!LooksLikeBrainScanOutput(outFull))
                return $"refusing to overwrite an unrelated file with --force: {outPath} (it does not look like a Brain Scan report or manifest).";
        }
        return null;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch { return false; }
    }

    private static bool HasReparsePointInChain(string dir)
    {
        try
        {
            var cur = new DirectoryInfo(dir);
            while (cur is not null)
            {
                if (cur.Exists && ((cur.Attributes & FileAttributes.ReparsePoint) != 0 || cur.LinkTarget is not null))
                    return true;
                cur = cur.Parent;
            }
        }
        catch { }
        return false;
    }

    private static string ResolveRealDirectory(string dir)
    {
        try
        {
            var di = new DirectoryInfo(dir);
            var target = di.ResolveLinkTarget(returnFinalTarget: true);
            return target?.FullName ?? di.FullName;
        }
        catch { return dir; }
    }

    private static string ResolveRealPath(string path)
    {
        try
        {
            if (Directory.Exists(path)) return ResolveRealDirectory(path);
            if (File.Exists(path))
            {
                var fi = new FileInfo(path);
                var target = fi.ResolveLinkTarget(returnFinalTarget: true);
                if (target is not null) return target.FullName;
            }
            var d = Path.GetDirectoryName(path);
            return string.IsNullOrEmpty(d) ? path : Path.Combine(ResolveRealDirectory(d), Path.GetFileName(path));
        }
        catch { return path; }
    }

    private static bool LooksLikeBrainScanOutput(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (fi.Length == 0) return false;
            int len = (int)Math.Min(fi.Length, 4096);
            var buf = new byte[len];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                int got = fs.Read(buf, 0, len);
                if (got <= 0) return false;
                var head = System.Text.Encoding.UTF8.GetString(buf, 0, got).TrimStart();
                if (head.StartsWith("# Brain Scan", StringComparison.Ordinal)) return true;
                if (head.StartsWith("{", StringComparison.Ordinal) &&
                    (head.Contains("\"tool\": \"brainscan ", StringComparison.Ordinal) ||
                     head.Contains("\"manifest_version\"", StringComparison.Ordinal) ||
                     head.Contains("\"content_root\"", StringComparison.Ordinal)))
                    return true;
            }
            return false;
        }
        catch { return false; }
    }
}
