using System.Text;
using System.Text.Json;
using BrainScan.Cli;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    public static void Output_UnscannedCoverageUsesOnePeriod()
    {
        var root = Dir("output-period");
        var model = Tiny().Build();
        var modelHex = V2Blob(root, model);
        var textHex = V2Blob(root, Encoding.UTF8.GetBytes("not-a-gguf"));
        var missing = new string('e', 64);
        var json = "{\"layers\":[" +
            V2Layer(modelHex) + "," +
            "{\"digest\":\"sha256:" + missing + "\"}," +
            "{\"digest\":\"sha256:" + textHex + "\"}," +
            "{}," +
            "\"nope\"]}";
        V2Manifest(root, Path.Combine("manifests-v2", "ollama.com", "library", "period", "latest"), json);

        var report = RunCheck("", V2Opt(root, "period"));
        string[] reasons =
        {
            "has no media type and its blob is missing and was not scanned.",
            "has no media type and is not a GGUF file and was not scanned.",
            "has no media type and no usable digest and was not scanned.",
            "is not a layer object and was not scanned.",
        };
        var notes = report.Health.Findings.Where(f => f.Code == "ollama-layer").Select(f => f.Message).ToList();
        Eq(4, notes.Count, string.Join(" | ", notes));
        foreach (var reason in reasons)
            True(notes.Any(n => n.Contains(reason, StringComparison.Ordinal)), reason + " :: " + string.Join(" | ", notes));
        foreach (var note in notes)
        {
            True(note.EndsWith(".", StringComparison.Ordinal), note);
            True(!note.Contains("..", StringComparison.Ordinal), note);
            Eq(1, note.Count(c => c == '.'), note);
        }

        var summary = report.Health.Findings.First(f => f.Code == "split-summary").Message;
        foreach (var reason in reasons)
            Eq(1, CountOf(summary, reason), reason);
        Eq(3, CountOf(summary, "; "), summary);
        True(summary.Contains("were not scanned:", StringComparison.Ordinal), summary);
        True(!summary.Contains("..", StringComparison.Ordinal), summary);
        True(!summary.Contains("was not scanned..", StringComparison.Ordinal), summary);
        True(summary.EndsWith(".", StringComparison.Ordinal), summary);

        var text = CheckReportWriter.Text(report, details: true, showTemplate: false);
        var markdown = CheckReportWriter.Markdown(report, "test");
        var jsonOut = CheckReportWriter.Json(report, "test");
        foreach (var rendered in new[] { text, markdown, jsonOut })
        {
            foreach (var reason in reasons)
                True(rendered.Contains(reason, StringComparison.Ordinal), reason);
            True(!rendered.Contains("..", StringComparison.Ordinal), rendered);
            True(!rendered.Contains("was not scanned..", StringComparison.Ordinal), rendered);
        }
        using var doc = JsonDocument.Parse(jsonOut);
        var covered = doc.RootElement.GetProperty("health").GetProperty("coverage").GetProperty("summary").GetString() ?? "";
        Eq(summary, covered, covered);
        Eq(model.LongLength, report.Health.BytesHashed, "hashed");
    }

    public static void Output_InteractiveLinesWrapOnWords()
    {
        var row = new StringBuilder();
        row.Append("  ").Append("[GOOD]".PadRight(14)).Append("  ").Append("  ").Append("File health".PadRight(18));
        row.Append("block_count stays whole (146560 of 146560 bytes) plus extra words that force the row to wrap");
        string checkRow = row.ToString();
        Eq(38, ConsoleLayout.TextColumn(checkRow), "reason column");
        var checkLines = OutputLines(ConsoleLayout.Wrap(checkRow, 64));
        True(checkLines[0].StartsWith("  [GOOD]", StringComparison.Ordinal), checkLines[0]);
        foreach (var line in checkLines)
            True(ConsoleLayout.VisibleWidth(line) <= 64, line);
        for (int i = 1; i < checkLines.Length; i++)
            True(checkLines[i].StartsWith(new string(' ', 38), StringComparison.Ordinal) && checkLines[i][38] != ' ', checkLines[i]);
        foreach (var token in new[] { "block_count", "(146560", "146560", "bytes)" })
            True(checkLines.Any(line => line.Contains(token, StringComparison.Ordinal)), token);

        string scanRow = "   [WARN] block_count stays whole (146560 of 146560 bytes) and more text here so wrapping happens";
        Eq(10, ConsoleLayout.TextColumn(scanRow), "scan message column");
        var scanLines = OutputLines(ConsoleLayout.Wrap(scanRow, 28));
        foreach (var line in scanLines)
            True(ConsoleLayout.VisibleWidth(line) <= 28, line);
        for (int i = 1; i < scanLines.Length; i++)
            True(scanLines[i].StartsWith(new string(' ', 10), StringComparison.Ordinal), scanLines[i]);
        True(scanLines.Any(line => line.Contains("block_count", StringComparison.Ordinal)), "scan word");
        True(scanLines.Any(line => line.Contains("(146560", StringComparison.Ordinal)), "scan bytes");

        string coverage = "  Coverage: 1 file (model.gguf). Hashed 12.3 KB of 12.3 KB (146560 of 146560 bytes). 2 additional layers were not scanned: note one. note two.";
        var coverageLines = OutputLines(ConsoleLayout.Wrap(coverage, 40));
        Eq("  Coverage: 1 file (model.gguf).", coverageLines[0], coverageLines[0]);
        True(coverageLines[1].StartsWith(new string(' ', 12) + "Hashed", StringComparison.Ordinal), coverageLines[1]);
        True(coverageLines.All(line => !line.Contains("Coverage:") || !line.Contains("Hashed")), "hashed leaves the coverage line");
        foreach (var line in coverageLines)
            True(ConsoleLayout.VisibleWidth(line) <= 40, line);
        True(coverageLines.Any(line => line.Contains("(146560", StringComparison.Ordinal) && line.Contains("bytes)", StringComparison.Ordinal)), "byte words stay whole");

        string plain = "alpha bravo charlie delta";
        string colored = "\u001b[32malpha\u001b[0m bravo charlie delta";
        var plainLines = OutputLines(ConsoleLayout.Wrap(plain, 16));
        var coloredLines = OutputLines(ConsoleLayout.Wrap(colored, 16));
        Eq(plainLines.Length, coloredLines.Length, "same breaks");
        for (int i = 0; i < plainLines.Length; i++)
        {
            Eq(plainLines[i], OutputStripAnsi(coloredLines[i]), coloredLines[i]);
            Eq(ConsoleLayout.VisibleWidth(plainLines[i]), ConsoleLayout.VisibleWidth(coloredLines[i]), plainLines[i]);
            True(ConsoleLayout.VisibleWidth(coloredLines[i]) <= 16, coloredLines[i]);
        }
        Eq(5, ConsoleLayout.VisibleWidth("\u001b[31mHello\u001b[0m"), "csi width");
        Eq(5, ConsoleLayout.VisibleWidth("\u009b31mHello\u009b0m"), "c1 width");
        Eq(5, ConsoleLayout.VisibleWidth("\u001b]0;title\u0007Hello"), "osc width");

        var bleed = OutputLines(ConsoleLayout.Wrap("\u001b[32malpha bravo\u001b[0m", 8));
        Eq(2, bleed.Length, string.Join(" | ", bleed));
        True(bleed[0].Contains("\u001b[32m", StringComparison.Ordinal) && bleed[0].Contains("\u001b[0m", StringComparison.Ordinal), bleed[0]);
        True(bleed[1].StartsWith("\u001b[32m", StringComparison.Ordinal) && bleed[1].Contains("bravo", StringComparison.Ordinal) && bleed[1].Contains("\u001b[0m", StringComparison.Ordinal), bleed[1]);
        Eq(5, ConsoleLayout.VisibleWidth(bleed[0]), bleed[0]);
        Eq(5, ConsoleLayout.VisibleWidth(bleed[1]), bleed[1]);

        string longWord = "\u001b[31m" + new string('Z', 30) + "\u001b[0m";
        var broken = OutputLines(ConsoleLayout.Wrap(longWord, 10));
        var seen = new StringBuilder();
        foreach (var line in broken)
        {
            True(ConsoleLayout.VisibleWidth(line) <= 10, line);
            True(!line.Contains("\u001b[", StringComparison.Ordinal) || line.Contains('m'), line);
            seen.Append(OutputStripAnsi(line));
        }
        Eq(new string('Z', 30), seen.ToString(), seen.ToString());

        var writer = new StringWriter();
        string unwrapped = checkRow + "\n" + coverage;
        Eq(unwrapped, ConsoleLayout.ForWriter(writer, unwrapped), "redirected writer");
        Eq(coverage, ConsoleLayout.Wrap(coverage, 0), "no width");

        var pair = SplitPair("output-wrap-real", ChatMl, null);
        var check = RunCheck(pair.Part1, Opt());
        var text = CheckReportWriter.Text(check, details: true, showTemplate: false);
        var markdown = CheckReportWriter.Markdown(check, "test");
        var checkJson = CheckReportWriter.Json(check, "test");
        OutputSameLine(text, "check text");
        OutputSameLine(markdown, "markdown");
        using (var checkDoc = JsonDocument.Parse(checkJson))
        {
            var checkSummary = checkDoc.RootElement.GetProperty("health").GetProperty("coverage").GetProperty("summary").GetString() ?? "";
            True(checkSummary.Contains("Coverage:", StringComparison.Ordinal) && checkSummary.Contains("Hashed ", StringComparison.Ordinal), checkSummary);
            True(!checkSummary.Contains('\n') && !checkSummary.Contains('\r'), checkSummary);
        }
        var health = HealthScanner.Scan(pair.Part1, new ScanOptions { HashFiles = true });
        var scanText = ReportWriter.Text(new[] { health }, details: true);
        OutputSameLine(scanText, "scan text");
        var scanJson = ReportWriter.Json(new[] { health }, "test");
        using (var scanDoc = JsonDocument.Parse(scanJson))
        {
            var scanSummary = scanDoc.RootElement.GetProperty("models")[0].GetProperty("coverage").GetProperty("summary").GetString() ?? "";
            True(scanSummary.Contains("Coverage:", StringComparison.Ordinal) && scanSummary.Contains("Hashed ", StringComparison.Ordinal), scanSummary);
            True(!scanSummary.Contains('\n'), scanSummary);
        }
        var wrapped = OutputLines(ConsoleLayout.Wrap(text, 72));
        foreach (var line in wrapped)
            True(ConsoleLayout.VisibleWidth(line) <= 72, line);
        True(wrapped.Any(line => line.Contains("Coverage:", StringComparison.Ordinal) && !line.Contains("Hashed", StringComparison.Ordinal)), "wrapped coverage");
        True(wrapped.Any(line => line.TrimStart().StartsWith("Hashed", StringComparison.Ordinal)), "wrapped hashed");
        var wrappedScan = OutputLines(ConsoleLayout.Wrap(scanText, 72));
        True(wrappedScan.Any(line => line.Contains("Coverage:", StringComparison.Ordinal) && !line.Contains("Hashed", StringComparison.Ordinal)), "wrapped scan coverage");
        True(wrappedScan.Any(line => line.TrimStart().StartsWith("Hashed", StringComparison.Ordinal)), "wrapped scan hashed");
    }

    public static void Output_PhasesCompleteInOrder()
    {
        var pair = SplitPair("output-phase-split", ChatMl, null);
        OutputAssertPhases(pair.Part1, expectHash: true, expectFiles: 2);
        var single = SaveTiny("output-phase-one");
        OutputAssertPhases(single, expectHash: true, expectFiles: 1);
        var plain = HealthScanner.Scan(single, new ScanOptions());
        Eq(0L, plain.BytesHashed, "a single file is not hashed unless asked");
        Eq(1, plain.Files.Count, "one file");

        var (oneCode, _, oneErr) = CheckCli(null, null, "check", single, "--no-ledger");
        True(oneCode != 3, oneErr);
        OutputAssertRedirect(oneErr);
        var (splitCode, splitOut, splitErr) = CheckCli(null, null, "check", pair.Part1, "--no-ledger");
        True(splitCode != 3, splitErr);
        OutputAssertRedirect(splitErr);
        OutputSameLine(splitOut, "check stdout");

        var (scanCode, _, scanErr) = Cli(single);
        True(scanCode != 3, scanErr);
        True(scanErr.Contains("Checking tensors", StringComparison.Ordinal) && scanErr.Contains("(100%)", StringComparison.Ordinal), scanErr);
        True(!scanErr.Contains("Hashing", StringComparison.Ordinal), scanErr);
        True(!scanErr.Contains("GiB", StringComparison.Ordinal) && !scanErr.Contains("MiB", StringComparison.Ordinal), scanErr);

        var (hashCode, _, hashErr) = Cli(single, "--sha256");
        True(hashCode != 3, hashErr);
        OutputAssertRedirect(hashErr);
        var (partCode, _, partErr) = Cli(pair.Part1);
        True(partCode != 3, partErr);
        OutputAssertRedirect(partErr);

        var (quietCode, _, quietErr) = Cli(single, "-q");
        True(quietCode != 3, quietErr);
        True(!quietErr.Contains("Checking tensors", StringComparison.Ordinal) && !quietErr.Contains("Hashing", StringComparison.Ordinal), quietErr);
        var (jsonCode, _, jsonErr) = Cli(single, "--json");
        True(jsonCode != 3, jsonErr);
        True(!jsonErr.Contains("Checking tensors", StringComparison.Ordinal) && !jsonErr.Contains("Hashing", StringComparison.Ordinal), jsonErr);
        var (checkJsonCode, _, checkJsonErr) = CheckCli(null, null, "check", single, "--json", "--no-ledger");
        True(checkJsonCode != 3, checkJsonErr);
        True(!checkJsonErr.Contains("Checking tensors", StringComparison.Ordinal) && !checkJsonErr.Contains("Hashing", StringComparison.Ordinal), checkJsonErr);
    }

    public static void Output_MissingLayerBlobIsWarned()
    {
        var root = Dir("output-missing-layers");
        var model = Tiny().Build();
        var modelHex = V2Blob(root, model);
        string layer(string media, string body) => "{\"mediaType\":\"" + media + "\"," + body + "}";
        string digest(char mark) => "\"digest\":\"sha256:" + new string(mark, 64) + "\"";
        var manifest = "{\"layers\":[" +
            V2Layer(modelHex) + "," +
            layer(OllamaModels.TemplateType, digest('1')) + "," +
            layer(OllamaModels.SystemType, "\"digest\":\"sha256:abcd\\u001b[31m\"") + "," +
            layer(OllamaModels.PromptType, digest('2')) + "," +
            "{\"mediaType\":\"" + OllamaModels.MessagesType + "\"}," +
            layer(OllamaModels.ProjectorType, digest('3')) + "," +
            layer(OllamaModels.ParamsType, digest('4')) + "," +
            layer(OllamaModels.LicenseType, "\"digest\":\"not-a-digest\"") + "," +
            layer(OllamaModels.LegacyManifestType, digest('5')) + "," +
            "{\"mediaType\":\"application/vnd.example.unknown\"," + digest('6') + "}" +
            "]}";
        V2Manifest(root, Path.Combine("manifests-v2", "ollama.com", "library", "missing", "latest"), manifest);

        var resolved = OllamaModels.Resolve(V2Opt(root, "missing"));
        True(resolved.ProjectorPath is null, "missing projector stays unset");
        var report = RunCheck("", V2Opt(root, "missing"));
        var notes = report.Health.Findings.Where(f => f.Code == "ollama-layer").ToList();
        Eq(9, notes.Count, string.Join(" | ", notes.Select(f => f.Message)));
        foreach (var note in notes)
            Eq(Severity.Warning, note.Severity, note.Message);
        OutputExpectLayer(notes, 2, "template", new string('1', 64));
        OutputExpectLayer(notes, 3, "system", "<U+001B>");
        var system = notes.Single(f => f.Message.Contains("Layer 3 (", StringComparison.Ordinal)).Message;
        True(system.Contains("[31m", StringComparison.Ordinal), system);
        True(!system.Contains('\u001b'), system);
        OutputExpectLayer(notes, 4, "prompt", new string('2', 64));
        OutputExpectLayer(notes, 5, "messages", "no digest");
        OutputExpectLayer(notes, 6, "projector", new string('3', 64));
        OutputExpectLayer(notes, 7, "params", new string('4', 64));
        OutputExpectLayer(notes, 8, "license", "not-a-digest");
        OutputExpectLayer(notes, 9, "legacy compatibility", new string('5', 64));
        var unknown = notes.Single(f => f.Message.Contains("Layer 10 (", StringComparison.Ordinal)).Message;
        True(unknown.Contains("unrecognized", StringComparison.Ordinal), unknown);
        True(unknown.Contains(new string('6', 64), StringComparison.Ordinal), unknown);
        True(!unknown.Contains("unknown", StringComparison.OrdinalIgnoreCase), unknown);

        True(report.Health.Verdict != Verdict.Good, report.Health.Verdict.ToString());
        True(report.Overall != CheckStatus.Good, report.Overall.ToString());
        var summary = report.Health.Findings.First(f => f.Code == "split-summary").Message;
        Eq(8, CountOf(summary, "; "), summary);
        True(!summary.Contains("..", StringComparison.Ordinal), summary);
        foreach (var note in notes)
            True(summary.Contains(note.Message, StringComparison.Ordinal), note.Message);
        Eq(model.LongLength, report.Health.BytesHashed, "hashed");
        Has(report.Health, "sha256-match", Severity.Info);
        var text = CheckReportWriter.Text(report, details: false, showTemplate: false);
        True(text.Contains("Layer 2", StringComparison.Ordinal) && text.Contains("template", StringComparison.Ordinal), text);
        True(!text.Contains("No broken weights or damage found.", StringComparison.Ordinal), text);

        var presentRoot = Dir("output-present-layers");
        var presentModel = Tiny().Build();
        var presentHex = V2Blob(presentRoot, presentModel);
        var templateHex = V2Blob(presentRoot, Encoding.UTF8.GetBytes(ChatMl));
        var systemHex = V2Blob(presentRoot, Encoding.UTF8.GetBytes("You are a guide."));
        var promptHex = V2Blob(presentRoot, Encoding.UTF8.GetBytes("Say hello."));
        var messagesHex = V2Blob(presentRoot, Encoding.UTF8.GetBytes("user says hi"));
        var projectorHex = V2Blob(presentRoot, Encoding.UTF8.GetBytes("projector-text"));
        var presentJson = "{\"layers\":[" +
            V2Layer(presentHex) + "," +
            V2Layer(templateHex, media: OllamaModels.TemplateType) + "," +
            V2Layer(systemHex, media: OllamaModels.SystemType) + "," +
            V2Layer(promptHex, media: OllamaModels.PromptType) + "," +
            V2Layer(messagesHex, media: OllamaModels.MessagesType) + "," +
            V2Layer(projectorHex, media: OllamaModels.ProjectorType) + "," +
            V2Layer(presentHex, media: OllamaModels.ParamsType) + "," +
            V2Layer(presentHex, media: OllamaModels.LicenseType) +
            "]}";
        V2Manifest(presentRoot, Path.Combine("manifests-v2", "ollama.com", "library", "present", "latest"), presentJson);
        var presentResolved = OllamaModels.Resolve(V2Opt(presentRoot, "present"));
        True(presentResolved.Template is not null && presentResolved.Template.Contains("<|im_start|>", StringComparison.Ordinal), presentResolved.Template ?? "");
        Eq("You are a guide.", presentResolved.System, "system");
        True(presentResolved.Templates.Any(t => t.Contains("Say hello.", StringComparison.Ordinal)), "prompt");
        True(presentResolved.Systems.Any(t => t.Contains("user says hi", StringComparison.Ordinal)), "messages");
        True(presentResolved.ProjectorPath is not null && presentResolved.ProjectorPath.Contains(projectorHex, StringComparison.Ordinal), "projector");
        var present = RunCheck("", V2Opt(presentRoot, "present"));
        True(!present.Health.Findings.Any(f => f.Code == "ollama-layer"), string.Join(" | ", present.Health.Findings.Select(f => f.Message)));
        Eq(1, present.Health.Files.Count, "params and license stay unread");
        Eq(presentModel.LongLength, present.Health.BytesHashed, "only the model is hashed");

        var holeRoot = Dir("output-missing-model");
        V2Manifest(holeRoot, Path.Combine("manifests-v2", "ollama.com", "library", "hole", "latest"),
            "{\"layers\":[" + V2Layer(new string('a', 64), "model-00002-of-00002.gguf") + "]}");
        try
        {
            OllamaModels.Resolve(V2Opt(holeRoot, "hole"));
            throw new Exception("missing model was accepted");
        }
        catch (FileNotFoundException ex)
        {
            True(ex.Message.Contains("model-00002-of-00002.gguf", StringComparison.Ordinal), ex.Message);
        }
    }

    private static void OutputExpectLayer(List<Finding> notes, int position, string type, string digest)
    {
        var message = notes.Single(f => f.Message.Contains("Layer " + position.ToString() + " (", StringComparison.Ordinal)).Message;
        True(message.Contains(type, StringComparison.Ordinal), message);
        True(message.Contains(digest, StringComparison.Ordinal), message);
    }

    private static void OutputAssertPhases(string path, bool expectHash, int expectFiles)
    {
        var seen = new List<ScanProgress>();
        var report = HealthScanner.Scan(path, new ScanOptions { HashFiles = expectHash }, new InlineProgress(seen.Add), CancellationToken.None);
        Eq(expectFiles, report.Files.Count, path);
        long size = report.Files.Sum(f => f.Length);
        Eq(size, report.BytesHashed, "every byte hashed");
        True(size > 0, "size");
        foreach (var tensor in report.Tensors)
            if (tensor.Bytes is long n && !tensor.Missing)
                Eq(n, tensor.BytesRead, tensor.Name);
        int lastTensor = seen.FindLastIndex(p => p.Stage == "tensors");
        int firstHash = seen.FindIndex(p => p.Stage == "hash");
        int lastHash = seen.FindLastIndex(p => p.Stage == "hash");
        True(lastTensor >= 0, "tensor progress");
        Eq(seen[lastTensor].OverallTotal, seen[lastTensor].OverallDone, "tensor 100");
        True(seen[lastTensor].OverallTotal > 0, "tensor total");
        if (expectHash)
        {
            True(firstHash > lastTensor, "hash starts after tensors");
            Eq(seen[lastHash].OverallDone, seen[lastHash].OverallTotal, "hash 100");
        }
        else
            True(firstHash < 0, "no hash");
        foreach (var p in seen)
        {
            if (p.OverallTotal > 0)
                True(p.OverallDone <= p.OverallTotal, p.Stage + " " + p.OverallDone + "/" + p.OverallTotal);
            if (p.OverallTotal <= 0) continue;
            var line = Fmt.PhaseLine(p.Stage, p.OverallDone, p.OverallTotal);
            True(line.Contains(" MB", StringComparison.Ordinal) || line.Contains(" GB", StringComparison.Ordinal), line);
            True(!line.Contains("GiB", StringComparison.Ordinal) && !line.Contains("MiB", StringComparison.Ordinal), line);
        }
    }

    private static void OutputAssertRedirect(string stderr)
    {
        var lines = stderr.Replace("\r\n", "\n").Split('\n');
        int tensorDone = Array.FindIndex(lines, line => line.Contains("Checking tensors", StringComparison.Ordinal) && line.Contains("(100%)", StringComparison.Ordinal));
        int hash = Array.FindIndex(lines, line => line.Contains("Hashing", StringComparison.Ordinal));
        int hashDone = Array.FindIndex(lines, line => line.Contains("Hashing", StringComparison.Ordinal) && line.Contains("(100%)", StringComparison.Ordinal));
        True(tensorDone >= 0, stderr);
        True(hash > tensorDone, stderr);
        True(hashDone >= hash, stderr);
        Eq(1, lines.Count(line => line.Contains("Checking tensors", StringComparison.Ordinal) && line.Contains("(100%)", StringComparison.Ordinal)), stderr);
        Eq(1, lines.Count(line => line.Contains("Hashing", StringComparison.Ordinal) && line.Contains("(100%)", StringComparison.Ordinal)), stderr);
        True(!lines.Take(tensorDone).Any(line => line.Contains("Hashing", StringComparison.Ordinal)), stderr);
        True(!lines.Skip(hash).Any(line => line.Contains("Checking tensors", StringComparison.Ordinal)), stderr);
        True(stderr.Contains(" MB", StringComparison.Ordinal) || stderr.Contains(" GB", StringComparison.Ordinal), stderr);
        True(!stderr.Contains("GiB", StringComparison.Ordinal) && !stderr.Contains("MiB", StringComparison.Ordinal), stderr);
        True(!stderr.Replace("\r\n", "").Contains('\r'), stderr);
    }

    private static void OutputSameLine(string text, string what)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        bool saw = false;
        foreach (var line in lines)
        {
            if (!line.Contains("Coverage:", StringComparison.Ordinal)) continue;
            saw = true;
            True(line.Contains("Hashed ", StringComparison.Ordinal), what + ": " + line);
        }
        True(saw, what + " had no coverage line");
    }

    private static string[] OutputLines(string text) =>
        text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');

    private static string OutputStripAnsi(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length;)
        {
            if (text[i] == '\u001b')
            {
                if (i + 1 < text.Length && text[i + 1] == '[')
                {
                    i += 2;
                    while (i < text.Length && !(text[i] >= '@' && text[i] <= '~')) i++;
                    if (i < text.Length) i++;
                    continue;
                }
                i += i + 1 < text.Length ? 2 : 1;
                continue;
            }
            if (text[i] == '\u009b')
            {
                i++;
                while (i < text.Length && !(text[i] >= '@' && text[i] <= '~')) i++;
                if (i < text.Length) i++;
                continue;
            }
            sb.Append(text[i]);
            i++;
        }
        return sb.ToString();
    }
}
