using System.Security.Cryptography;
using System.Text;
using BrainScan.Cli;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    // 0.2.10: byte-progress formatting (MB and GB, 0%, 50%, 100%)
    public static void Spinner0210_ByteProgressFormatting()
    {
        const long MB = 1024L * 1024;
        const long GB = MB * 1024;
        Eq("0.0 / 524.3 MB (0%)", Fmt.ProgressBytes(0, 500 * MB), "MB 0%");
        Eq("262.1 / 524.3 MB (50%)", Fmt.ProgressBytes(250 * MB, 500 * MB), "MB 50%");
        Eq("524.3 / 524.3 MB (100%)", Fmt.ProgressBytes(500 * MB, 500 * MB), "MB 100%");
        long total = (long)(21.5 * GB);
        Eq("0.0 / 23.1 GB (0%)", Fmt.ProgressBytes(0, total), "GB 0%");
        Eq("11.5 / 23.1 GB (50%)", Fmt.ProgressBytes(total / 2, total), "GB 50%");
        Eq("23.1 / 23.1 GB (100%)", Fmt.ProgressBytes(total, total), "GB 100%");
        Eq("0.0 / 0.0 MB (0%)", Fmt.ProgressBytes(0, 0), "empty file");
        Eq(Fmt.ProgressBytes(1, 2), LiveSpinner.FormatBytes(1, 2), "spinner uses the same format");
    }

    public static void DecimalSizes_PrintsFortyTwoPointFourGigabytes()
    {
        const long bytes = 42_378_167_072;
        Eq("42.4 GB", Fmt.Bytes(bytes), "decimal gigabytes");
        Eq("42.4 GB of 42.4 GB (42378167072 of 42378167072 bytes)", Fmt.HashedOf(bytes, bytes), "coverage line");
        Eq("42.4 / 42.4 GB (100%)", Fmt.ProgressBytes(bytes, bytes), "progress");
        Eq(Fmt.ProgressBytes(bytes, bytes), LiveSpinner.FormatBytes(bytes, bytes), "spinner uses the same format");
        Eq("1,048,576 bytes", Fmt.ExactBytes(1024L * 1024L), "binary limit stays an exact count");
    }

    // 0.2.10: non-interactive / redirected / --json / -q runs emit no spinner frames and no \r
    public static void Spinner0210_NoSpinnerWhenNotInteractive()
    {
        var dir = Dir("spin0210-model");
        var path = Write("tiny.gguf", Tiny().Build(), dir);
        var frames = "⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏";
        void NoNoise(string text, string what)
        {
            True(!text.Replace("\r\n", "").Contains('\r'), what + ": no carriage return");
            True(!text.Any(c => frames.Contains(c)), what + ": no spinner frame");
            True(!text.Contains('\u001b'), what + ": no ANSI escape");
        }
        foreach (var args in new[]
        {
            new[] { "check", path, "--no-ledger" },
            new[] { "check", path, "--no-ledger", "--json" },
            new[] { path },
            new[] { path, "-q" },
            new[] { path, "--json" },
            new[] { dir },
        })
        {
            var so = new StringWriter(); var se = new StringWriter();
            CliApp.Run(args, so, se, CancellationToken.None, new CheckClients { Hub = new FakeHub(), Ollama = new FakeOllama(), Process = new FakeProcess(), OllamaModelsDir = Dir("spin0210-ollama"), NoLedger = true });
            NoNoise(so.ToString(), string.Join(" ", args) + " stdout");
            NoNoise(se.ToString(), string.Join(" ", args) + " stderr");
        }

        // A disabled spinner writes nothing at all, even when status updates arrive.
        var sink = new StringWriter();
        using (var s = new LiveSpinner(sink, enabled: false))
        {
            s.Status("Hashing x.gguf...");
            Thread.Sleep(250);
        }
        Eq("", sink.ToString(), "disabled spinner writes nothing");
    }

    // 0.2.10: enabled spinner animates, overwrites one line, sanitizes labels, and clears on stop
    public static void Spinner0210_EnabledSpinnerAnimatesAndClears()
    {
        var sink = new StringWriter();
        using (var s = new LiveSpinner(sink, enabled: true, braille: true))
        {
            s.Status("Hashing na\u202Esty\u001b.gguf... 1.0 / 2.0 GB (50%)");
            Thread.Sleep(450);
            s.Status("Checking chat template...");
            Thread.Sleep(250);
        }
        var text = sink.ToString();
        True(text.Contains('\r'), "spinner overwrites with \\r");
        True(text.Any(c => "⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏".Contains(c)), "braille frames drawn");
        True(text.Contains("Checking chat template...", StringComparison.Ordinal), "status updated");
        True(!text.Contains('\u202E') && !text.Contains('\u001b'), "bidi/control chars sanitized");
        True(text.Contains("<U+202E>", StringComparison.Ordinal), "bidi shown as token");
        True(text.EndsWith("\r", StringComparison.Ordinal), "line cleared on stop: " + text[^Math.Min(20, text.Length)..]);
        int len = text.Length;
        Thread.Sleep(250);
        Eq(len, sink.ToString().Length, "nothing written after stop");

        var ascii = new StringWriter();
        using (var s = new LiveSpinner(ascii, enabled: true, braille: false)) { s.Status("Scanning"); Thread.Sleep(350); }
        True(!ascii.ToString().Any(c => "⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏".Contains(c)), "ASCII fallback has no braille");
        True(ascii.ToString().IndexOfAny(new[] { '|', '/', '-' }) >= 0, "ASCII frames drawn");
    }

    // 0.2.10: streaming SHA-256 matches SHA256.HashData and reports monotonic progress up to totalBytes
    public static void Spinner0210_StreamingHashProgressMatchesAndIsMonotonic()
    {
        var dir = Dir("spin0210-hash");
        var data = Tiny().Build();
        var big = new byte[data.Length + 9 * 1024 * 1024];
        Array.Copy(data, big, data.Length);
        new Random(7).NextBytes(big.AsSpan(data.Length));
        // Keep a valid GGUF header; trailing bytes are fine for hashing.
        var path = Write("hash.gguf", big, dir);
        var expected = Convert.ToHexString(SHA256.HashData(big)).ToLowerInvariant();

        var seen = new List<ScanProgress>();
        var report = HealthScanner.Scan(path, new ScanOptions { HashFiles = true }, new SyncProgressForTest(seen), CancellationToken.None);
        var file = report.Files.Single();
        Eq(expected, file.Sha256 ?? "", "streamed SHA-256 equals SHA256.HashData");
        var hash = seen.Where(p => p.Stage == "hash").ToList();
        True(hash.Count >= 3, "hash progress reported several times: " + hash.Count);
        long last = -1;
        foreach (var p in hash)
        {
            True(p.BytesRead >= last, "monotonic");
            Eq(big.Length, p.BytesTotal, "total bytes");
            last = p.BytesRead;
        }
        Eq((long)big.Length, hash[^1].BytesRead, "progress ends at totalBytes");

        bool cancelled = false;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        try { HealthScanner.Scan(path, new ScanOptions { HashFiles = true }, null, cts.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        True(cancelled, "cancelled token stops the scan");
    }

    private sealed class SyncProgressForTest : IProgress<ScanProgress>
    {
        private readonly List<ScanProgress> _list;
        public SyncProgressForTest(List<ScanProgress> list) => _list = list;
        public void Report(ScanProgress value) { lock (_list) _list.Add(value); }
    }
}
