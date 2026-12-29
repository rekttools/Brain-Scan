using System.Globalization;
using System.Text;
using System.Text.Json;

namespace BrainScan.Core;

/// <summary>Text, Markdown and JSON output. No full paths are written unless asked.</summary>
public static class ReportWriter
{
    public static string VerdictWord(Verdict v) => v switch { Verdict.Good => "GOOD", Verdict.Warning => "WARNING", _ => "BAD" };

    /// <summary>Human-readable text: a summary table then the reasons for each model.</summary>
    public static string Text(IReadOnlyList<ModelReport> reports, bool details = false, int maxReasons = 12)
    {
        var sb = new StringBuilder();
        int wName = Math.Max(5, Math.Min(60, reports.Count == 0 ? 5 : reports.Max(r => TextSanitizer.Clean(r.Label).Length)));
        sb.AppendLine($"{"Verdict",-8}  {"Size",9}  {"Tensors",7}  {"Read",9}  {"Time",7}  {"Model".PadRight(wName)}");
        sb.AppendLine(new string('-', 8 + 2 + 9 + 2 + 7 + 2 + 9 + 2 + 7 + 2 + wName));
        foreach (var r in reports)
        {
            var cleanLabel = TextSanitizer.Clean(r.Label);
            var name = cleanLabel.Length > wName ? cleanLabel[..(wName - 1)] + "~" : cleanLabel;
            sb.AppendLine($"{VerdictWord(r.Verdict),-8}  {Fmt.Bytes(r.TotalBytes),9}  {r.Tensors.Count,7}  {Fmt.Bytes(r.BytesRead),9}  {r.Elapsed.TotalSeconds,6:F1}s  {name}");
        }
        foreach (var r in reports)
        {
            sb.AppendLine();
            sb.AppendLine($"== {TextSanitizer.Clean(r.FullLabel)}: {VerdictWord(r.Verdict)} ({r.Mode.ToString().ToLowerInvariant()} scan)");
            var problems = r.Ordered.Where(f => f.Severity > Severity.Info).ToList();
            if (problems.Count == 0) sb.AppendLine("   No problems found.");
            foreach (var f in problems.Take(maxReasons)) sb.AppendLine("   " + TextSanitizer.Clean(Line(f, r)));
            if (problems.Count > maxReasons) sb.AppendLine($"   ...and {problems.Count - maxReasons} more (use --json for all).");
            foreach (var f in r.Findings.Where(f => f.Severity == Severity.Info)) sb.AppendLine("   " + TextSanitizer.Clean(Line(f, r)));
            foreach (var kv in r.Info) sb.AppendLine($"   {TextSanitizer.Clean(kv.Key)}: {TextSanitizer.Clean(kv.Value)}");
            if (r.ContentRoot is not null) sb.AppendLine($"   content_root: {r.ContentRoot}");
            foreach (var f in r.Files.Where(f => f.Sha256 is not null)) sb.AppendLine($"   sha256 {TextSanitizer.Clean(r.LabelForFile(Path.GetFileName(f.Path)))}: {f.Sha256}");
            if (details)
            {
                sb.AppendLine("   Top tensors by outlier ratio:");
                foreach (var t in r.Tensors.Where(t => !t.Missing).OrderByDescending(t => Math.Max(t.OutlierRatio, t.ScaleOutlierRatio)).Take(10))
                    sb.AppendLine($"     {Math.Max(t.OutlierRatio, t.ScaleOutlierRatio),10:N1}x  {t.Type,-8} max {t.MaxAbs.ToString("G4", CultureInfo.InvariantCulture),-10} {TextSanitizer.Clean(t.Name)}");
            }
        }
        return sb.ToString();
    }

    private static string Line(Finding f, ModelReport r)
    {
        string tag = f.Severity switch { Severity.Bad => "BAD ", Severity.Warning => "WARN", _ => "info" };
        string where = f.Tensor is not null ? f.Tensor + ": " : f.File is not null && f.Severity > Severity.Info ? r.LabelForFile(f.File) + ": " : "";
        return $"[{tag}] {where}{f.Message}";
    }

    /// <summary>Markdown report for saving as a note.</summary>
    public static string Markdown(IReadOnlyList<ModelReport> reports, string toolVersion)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Brain Scan report");
        sb.AppendLine();
        sb.AppendLine($"Tool: {toolVersion}. Generated {DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture)}.");
        sb.AppendLine();
        sb.AppendLine("| Verdict | Model | Size | Tensors | Mode |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var r in reports)
            sb.AppendLine($"| {VerdictWord(r.Verdict)} | {TextSanitizer.CleanMarkdown(r.Label)} | {Fmt.Bytes(r.TotalBytes)} | {r.Tensors.Count} | {r.Mode} |");
        foreach (var r in reports)
        {
            sb.AppendLine();
            sb.AppendLine($"## {TextSanitizer.CleanMarkdown(r.FullLabel)}: {VerdictWord(r.Verdict)}");
            sb.AppendLine();
            foreach (var f in r.Ordered) sb.AppendLine("- " + TextSanitizer.CleanMarkdown(Line(f, r)));
            foreach (var kv in r.Info) sb.AppendLine($"- {TextSanitizer.CleanMarkdown(kv.Key)}: {TextSanitizer.CleanMarkdown(kv.Value)}");
        }
        return sb.ToString();
    }

    /// <summary>Machine-readable JSON (trim-safe, no reflection).</summary>
    public static string Json(IReadOnlyList<ModelReport> reports, string toolVersion, bool includeTensors = false, bool fullPaths = false)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("tool", toolVersion);
            var worst = reports.Count == 0 ? Verdict.Good : reports.Max(r => r.Verdict);
            w.WriteString("overall", VerdictWord(worst));
            w.WriteStartArray("models");
            foreach (var r in reports)
            {
                w.WriteStartObject();
                w.WriteString("name", r.DisplayName);
                w.WriteStartArray("model_names");
                foreach (var n in r.ModelNames) w.WriteStringValue(n);
                w.WriteEndArray();
                if (r.IsOllamaBlob) w.WriteBoolean("in_ollama_manifest", r.ModelNames.Count > 0);
                if (fullPaths) w.WriteString("path", r.Path);
                w.WriteString("verdict", VerdictWord(r.Verdict));
                w.WriteString("mode", r.Mode.ToString().ToLowerInvariant());
                w.WriteNumber("size_bytes", r.TotalBytes);
                w.WriteNumber("bytes_read", r.BytesRead);
                w.WriteNumber("tensor_count", r.Tensors.Count);
                w.WriteNumber("seconds", Math.Round(r.Elapsed.TotalSeconds, 3));
                if (r.ContentRoot is not null) w.WriteString("content_root", r.ContentRoot);
                w.WriteStartObject("info");
                foreach (var kv in r.Info) w.WriteString(kv.Key, kv.Value);
                w.WriteEndObject();
                w.WriteStartArray("files");
                foreach (var f in r.Files)
                {
                    w.WriteStartObject();
                    w.WriteString("name", Path.GetFileName(f.Path));
                    var part = PartNames.Label(f);
                    if (!string.Equals(part, Path.GetFileName(f.Path), StringComparison.Ordinal))
                        w.WriteString("part_name", part);
                    w.WriteNumber("size_bytes", f.Length);
                    w.WriteBoolean("header_ok", f.HeaderOk);
                    w.WriteNumber("gguf_version", f.Version);
                    w.WriteNumber("tensor_count", f.TensorCount);
                    w.WriteNumber("trailing_zero_bytes", f.TrailingZeroBytes);
                    if (f.Sha256 is not null) w.WriteString("sha256", f.Sha256);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("findings");
                foreach (var f in r.Ordered)
                {
                    w.WriteStartObject();
                    w.WriteString("severity", f.Severity.ToString().ToLowerInvariant());
                    w.WriteString("code", f.Code);
                    if (f.Tensor is not null) w.WriteString("tensor", f.Tensor);
                    if (f.File is not null) w.WriteString("file", f.File);
                    w.WriteString("message", f.Message);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                CheckReportWriter.WriteCoverageJson(w, r);
                if (includeTensors)
                {
                    w.WriteStartArray("tensors");
                    foreach (var t in r.Tensors)
                    {
                        w.WriteStartObject();
                        w.WriteString("name", t.Name);
                        w.WriteString("type", t.Type);
                        w.WriteStartArray("dims"); foreach (var d in t.Dims) w.WriteNumberValue(d); w.WriteEndArray();
                        w.WriteString("check", t.Depth switch { CheckDepth.Values => "values", CheckDepth.ScalesOnly => "scales", _ => "layout" });
                        w.WriteBoolean("missing", t.Missing);
                        w.WriteBoolean("sampled", t.Sampled);
                        w.WriteNumber("bytes_read", t.BytesRead);
                        w.WriteNumber("nan", t.NaNCount);
                        w.WriteNumber("inf", t.InfCount);
                        w.WriteNumber("max_abs", Finite(t.MaxAbs));
                        w.WriteNumber("median_abs", Finite(t.MedianAbs));
                        w.WriteNumber("outlier_ratio", Finite(Math.Round(t.OutlierRatio, 2)));
                        w.WriteNumber("scale_outlier_ratio", Finite(Math.Round(t.ScaleOutlierRatio, 2)));
                        w.WriteNumber("bad_scales", t.ScaleNaNOrInf);
                        w.WriteNumber("zero_blocks", t.ZeroBlocks);
                        w.WriteNumber("blocks_checked", t.BlocksChecked);
                        if (t.Sha256 is not null) w.WriteString("sha256", t.Sha256);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static double Finite(double d) => double.IsFinite(d) ? d : 0;
}
