using System.Globalization;
using System.Text;
using System.Text.Json;

namespace BrainScan.Core;

/// <summary>Human, Markdown, and JSON output for <see cref="ModelChecker"/>. No full paths.</summary>
public static class CheckReportWriter
{
    public const string MalwareNote =
        "Why there's no malware check: a GGUF file can't run code on its own. The real risk spots are the chat template (check 3) and the program that loads the file. Keep Ollama and llama.cpp up to date.";

    public static int ExitCode(ModelCheckReport report) => report.Overall switch
    {
        CheckStatus.Warning => 1,
        CheckStatus.Bad => 2,
        _ => 0,
    };

    public static string Text(ModelCheckReport report, bool details, bool showTemplate)
    {
        var sb = new StringBuilder();
        sb.Append("Brain Scan check: ").AppendLine(TextSanitizer.Clean(report.Health.FullLabel));
        sb.Append("Overall: ").Append(Word(report.Overall));
        int n = report.ProblemCount;
        if (n == 1) sb.Append(" (1 thing to look at)");
        else if (n > 1) sb.Append(" (").Append(n.ToString(CultureInfo.InvariantCulture)).Append(" things to look at)");
        sb.AppendLine();
        Row(sb, HealthStatus(report.Health), null, "File health", HealthReason(report.Health), "", false);
        if (details)
        {
            foreach (var f in report.Health.Findings.Where(f => f.Severity > Severity.Info))
                sb.Append("      ").AppendLine(TextSanitizer.Clean(f.Message));
        }
        var coverage = CoverageSummary(report.Health);
        if (coverage is not null)
            sb.Append("  ").AppendLine(TextSanitizer.Clean(coverage));
        foreach (var c in report.Checks)
            Row(sb, c.Status, c.Number, c.Title, c.Reason, c.WhatToDo, details ? true : false, details ? c : null);
        if (showTemplate)
        {
            sb.AppendLine();
            if (report.Templates.Count == 0) sb.AppendLine("No chat template to show.");
            foreach (var t in report.Templates)
            {
                sb.Append(TextSanitizer.Clean(t.Source)).Append(" (").Append(t.Text.Length.ToString("N0", CultureInfo.InvariantCulture)).Append(" characters, SHA-256 ").Append(t.Sha256).AppendLine("):");
                sb.AppendLine(TemplateCheck.ShowHidden(t.Text));
            }
        }
        sb.AppendLine();
        sb.AppendLine(MalwareNote);
        return sb.ToString();
    }

    public static string Markdown(ModelCheckReport report, string toolVersion)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Brain Scan check");
        sb.AppendLine();
        sb.Append("Tool: ").Append(toolVersion).Append(". Model: ").AppendLine(TextSanitizer.CleanMarkdown(report.Health.FullLabel));
        sb.Append("Overall: ").AppendLine(Word(report.Overall));
        sb.AppendLine();
        sb.Append("- **File health** (").Append(Word(HealthStatus(report.Health))).Append("): ").AppendLine(TextSanitizer.CleanMarkdown(HealthReason(report.Health)));
        var coverage = CoverageSummary(report.Health);
        if (coverage is not null)
            sb.Append("- ").AppendLine(TextSanitizer.CleanMarkdown(coverage));
        foreach (var c in report.Checks)
        {
            sb.Append("- **").Append(c.Number).Append(" ").Append(TextSanitizer.CleanMarkdown(c.Title)).Append("** (").Append(Word(c.Status)).Append("): ").AppendLine(TextSanitizer.CleanMarkdown(c.Reason));
            if (!string.IsNullOrWhiteSpace(c.WhatToDo))
                sb.Append("  - What to do: ").AppendLine(TextSanitizer.CleanMarkdown(c.WhatToDo));
            WriteDetailLines(sb, c, "  ", markdown: true);
        }
        if (report.Templates.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Chat templates");
            foreach (var t in report.Templates)
            {
                sb.AppendLine();
                var safeText = TemplateCheck.ShowHidden(t.Text);
                var fence = TextSanitizer.MarkdownFence(safeText);
                sb.Append("### ").Append(TextSanitizer.CleanMarkdown(t.Source)).Append(" (").Append(t.Text.Length.ToString(CultureInfo.InvariantCulture)).AppendLine(" characters)");
                sb.AppendLine();
                sb.Append(fence).AppendLine("text");
                sb.AppendLine(safeText);
                sb.AppendLine(fence);
            }
        }
        sb.AppendLine();
        sb.AppendLine(MalwareNote);
        return sb.ToString();
    }

    public static string Json(ModelCheckReport report, string toolVersion)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("tool", toolVersion);
            w.WriteString("name", report.Health.DisplayName);
            w.WriteStartArray("model_names");
            foreach (var mn in report.Health.ModelNames) w.WriteStringValue(mn);
            w.WriteEndArray();
            if (report.Health.IsOllamaBlob) w.WriteBoolean("in_ollama_manifest", report.Health.ModelNames.Count > 0);
            w.WriteString("overall", Word(report.Overall));
            w.WriteString("notice", report.Notice ?? "");
            w.WriteString("malware_note", MalwareNote);
            WriteHealth(w, report.Health);
            w.WriteStartArray("checks");
            foreach (var c in report.Checks)
            {
                w.WriteStartObject();
                w.WriteNumber("number", c.Number);
                w.WriteString("id", c.Id);
                w.WriteString("title", c.Title);
                w.WriteString("status", Word(c.Status));
                w.WriteString("reason", c.Reason);
                w.WriteString("what_to_do", c.WhatToDo);
                w.WriteStartArray("details");
                foreach (var d in c.Details) w.WriteStringValue(d);
                w.WriteEndArray();
                w.WriteStartObject("data");
                foreach (var kv in c.Data) w.WriteString(kv.Key, kv.Value);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("templates");
            foreach (var t in report.Templates)
            {
                w.WriteStartObject();
                w.WriteString("source", t.Source);
                w.WriteString("sha256", t.Sha256);
                w.WriteNumber("length", t.Text.Length);
                w.WriteString("text", t.Text);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteHealth(Utf8JsonWriter w, ModelReport health)
    {
        w.WriteStartObject("health");
        w.WriteString("verdict", ReportWriter.VerdictWord(health.Verdict));
        w.WriteString("mode", health.Mode.ToString().ToLowerInvariant());
        w.WriteNumber("size_bytes", health.TotalBytes);
        w.WriteNumber("bytes_read", health.BytesRead);
        w.WriteNumber("tensor_count", health.Tensors.Count);
        w.WriteNumber("seconds", Math.Round(health.Elapsed.TotalSeconds, 3));
        w.WriteStartArray("files");
        foreach (var f in health.Files)
        {
            w.WriteStartObject();
            w.WriteString("name", Path.GetFileName(f.Path));
            var part = PartNames.Label(f);
            if (!string.Equals(part, Path.GetFileName(f.Path), StringComparison.Ordinal))
                w.WriteString("part_name", part);
            w.WriteNumber("size_bytes", f.Length);
            w.WriteBoolean("header_ok", f.HeaderOk);
            if (f.Sha256 is not null) w.WriteString("sha256", f.Sha256);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("findings");
        foreach (var f in health.Ordered)
        {
            w.WriteStartObject();
            w.WriteString("severity", f.Severity.ToString().ToLowerInvariant());
            w.WriteString("code", f.Code);
            if (f.Tensor is not null) w.WriteString("tensor", f.Tensor);
            if (f.File is not null) w.WriteString("file", Path.GetFileName(f.File));
            w.WriteString("message", f.Message);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        WriteCoverageJson(w, health);
        w.WriteEndObject();
    }

    internal static string? CoverageSummary(ModelReport health) =>
        health.Findings.FirstOrDefault(f => f.Code == "split-summary")?.Message;

    internal static void WriteCoverageJson(Utf8JsonWriter w, ModelReport health)
    {
        var summary = CoverageSummary(health);
        if (summary is null) return;
        w.WriteStartObject("coverage");
        int parts = health.Files.Count;
        if (health.Info.TryGetValue("parts", out var recorded) && int.TryParse(recorded, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0)
            parts = n;
        w.WriteNumber("parts", parts);
        w.WriteNumber("files", health.Files.Count);
        w.WriteNumber("bytes_hashed", health.BytesHashed);
        w.WriteNumber("bytes_total", health.TotalBytes);
        w.WriteString("summary", summary);
        w.WriteStartArray("part_names");
        foreach (var f in health.Files) w.WriteStringValue(PartNames.Label(f));
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void Row(StringBuilder sb, CheckStatus status, int? number, string title, string reason, string what, bool details, CheckResult? check = null)
    {
        sb.Append("  ").Append(Tag(status).PadRight(14));
        sb.Append(number is int n ? n.ToString(CultureInfo.InvariantCulture).PadLeft(2) : "  ");
        sb.Append("  ").Append(title.PadRight(18)).AppendLine(TextSanitizer.Clean(reason));
        if (!string.IsNullOrWhiteSpace(what) && status is CheckStatus.Warning or CheckStatus.Bad)
            sb.Append("  ").Append("".PadRight(36)).Append("What to do: ").AppendLine(TextSanitizer.Clean(what));
        if (details && check is not null)
            WriteDetailLines(sb, check, "  " + "".PadRight(36), markdown: false);
    }

    private static void WriteDetailLines(StringBuilder sb, CheckResult check, string indent, bool markdown)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in check.Details)
        {
            if (HideDetail(check, d) || !seen.Add(d)) continue;
            if (markdown) sb.Append(indent).Append("- ").AppendLine(TextSanitizer.CleanMarkdown(d));
            else sb.Append(indent).AppendLine(TextSanitizer.Clean(d));
        }
        foreach (var kv in check.Data)
        {
            var line = kv.Key + ": " + kv.Value;
            if (HideDetail(check, line) || !seen.Add(line)) continue;
            if (markdown)
                sb.Append(indent).Append("- ").Append(TextSanitizer.CleanMarkdown(kv.Key)).Append(": ").AppendLine(TextSanitizer.CleanMarkdown(kv.Value));
            else
                sb.Append(indent).Append(TextSanitizer.Clean(kv.Key)).Append(": ").AppendLine(TextSanitizer.Clean(kv.Value));
        }
    }

    private static bool HideDetail(CheckResult check, string line)
    {
        if (check.Status is not (CheckStatus.Warning or CheckStatus.Bad)) return false;
        return line.StartsWith("Chat template looks ordinary", StringComparison.Ordinal)
            || line.StartsWith("The label matches what is inside", StringComparison.Ordinal)
            || line.StartsWith("Tokenizer looks consistent", StringComparison.Ordinal)
            || line.StartsWith("Self-consistent", StringComparison.Ordinal)
            || line.StartsWith("This file uses a known architecture and known tensor types.", StringComparison.Ordinal)
            || line.Equals("All tensor types are known.", StringComparison.Ordinal)
            || line.StartsWith("Compared with nothing; settings look self-consistent.", StringComparison.Ordinal);
    }

    private static string Tag(CheckStatus status) => status switch
    {
        CheckStatus.Good => "[GOOD]",
        CheckStatus.Warning => "[WARNING]",
        CheckStatus.Bad => "[BAD]",
        _ => "[NOT CHECKED]",
    };

    public static string Word(CheckStatus status) => status switch
    {
        CheckStatus.Good => "GOOD",
        CheckStatus.Warning => "WARNING",
        CheckStatus.Bad => "BAD",
        _ => "NOT_CHECKED",
    };

    private static CheckStatus HealthStatus(ModelReport health) => health.Verdict switch
    {
        Verdict.Warning => CheckStatus.Warning,
        Verdict.Bad => CheckStatus.Bad,
        _ => CheckStatus.Good,
    };

    private static string HealthReason(ModelReport health)
    {
        if (health.Verdict == Verdict.Good) return "No broken weights or damage found.";
        var severity = health.Verdict == Verdict.Bad ? Severity.Bad : Severity.Warning;
        var finding = health.Findings.FirstOrDefault(f => f.Severity == severity);
        return finding?.Message ?? "The file has a problem.";
    }
}
