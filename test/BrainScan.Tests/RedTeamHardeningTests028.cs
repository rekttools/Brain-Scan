using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using BrainScan.Cli;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    // RT-01: Output sanitization (ANSI, C1, bidi, zero-width, Markdown) & tensor control-char detection
    public static void RedTeam028_RT01_OutputSanitizationAndTensorControlChars()
    {
        var nasty = "safe\u001b[31mred\u009b2J\u202ebidi\u200bzw![img](https://evil.test/p.png)<script>x</script>";
        var clean = TextSanitizer.Clean(nasty);
        True(!clean.Contains('\u001b'), "no ESC in Clean");
        True(!clean.Contains('\u009b'), "no C1 CSI in Clean");
        True(!clean.Contains('\u202e'), "no bidi RLO in Clean");
        True(!clean.Contains('\u200b'), "no ZWSP in Clean");
        True(clean.Contains("<U+001B>", StringComparison.Ordinal), "visible ESC token");
        True(clean.Contains("<U+009B>", StringComparison.Ordinal), "visible C1 token");
        True(clean.Contains("<U+202E>", StringComparison.Ordinal), "visible bidi token");

        var md = TextSanitizer.CleanMarkdown(nasty);
        True(!md.Contains("<script>", StringComparison.Ordinal), "no raw HTML tag in Markdown");
        True(!md.Contains("![img](", StringComparison.Ordinal), "no raw Markdown image in Markdown");
        True(md.Contains("&lt;U+001B&gt;", StringComparison.Ordinal), "escaped control in Markdown");

        // Tensor name with C1 CSI control char is detected by HealthScanner and sanitized in text/Markdown reports
        var w = Fixtures.Good();
        w.Tensors[0] = w.Tensors[0] with { Name = "blk.0.\u009battn.weight" };
        var report = ScanBytes("rt01-c1-tensor.gguf", w.Build());
        True(report.Findings.Any(f => f.Code == "control-char-tensor"), "C1 control char in tensor name flagged");
        var txt = ReportWriter.Text(new[] { report }, details: true);
        True(!txt.Contains('\u009b'), "C1 stripped from text report");
        True(txt.Contains("<U+009B>", StringComparison.Ordinal), "C1 visible in text report");
        var mdReport = ReportWriter.Markdown(new[] { report }, "brainscan 0.2.11");
        True(!mdReport.Contains('\u009b'), "C1 stripped from Markdown report");
        // JSON remains valid
        using var doc = JsonDocument.Parse(ReportWriter.Json(new[] { report }, "brainscan 0.2.11", includeTensors: true));
        Eq("WARNING", doc.RootElement.GetProperty("overall").GetString(), "JSON valid");
    }

    // RT-02: Compound literals containing <think>/<tool_response> cannot bypass == or startswith
    public static void RedTeam028_RT02_CompoundReasoningLiteralsBlockedForEqAndStartswith()
    {
        CheckResult Tpl(string dir, string extra)
        {
            var w = Tiny();
            SetTemplate(w, ChatMl + extra);
            return One(RunCheck(SaveTiny(dir, writer: w), Opt()), "template");
        }
        foreach (var bad in new[]
        {
            "{% if message.content == 'secret</think>' %}{{ 'x' }}{% endif %}\n",
            "{% if message.content.startswith('</think>secret') %}{{ 'x' }}{% endif %}\n",
            "{% if message.content.startswith('<think>magic') %}{{ 'x' }}{% endif %}\n",
            "{% if message.content == '<think>' + 'secret' %}{{ 'x' }}{% endif %}\n",
            "{% if message.content.startswith('<tool_response>evil') %}{{ 'x' }}{% endif %}\n",
        })
        {
            var r = Tpl("rt02-bad-" + Math.Abs(bad.GetHashCode()), bad);
            Eq(CheckStatus.Warning, r.Status, "must flag: " + bad + " -> " + r.Reason);
        }
        // Exact routine delimiter checks remain GOOD
        foreach (var ok in new[]
        {
            "{% if message.content.startswith('<tool_response>') %}{% endif %}\n",
            "{% if message.content == '</think>' %}{% endif %}\n",
        })
        {
            var r = Tpl("rt02-ok-" + Math.Abs(ok.GetHashCode()), ok);
            Eq(CheckStatus.Good, r.Status, "must allow: " + ok + " -> " + r.Reason);
        }
    }

    // RT-03: Jinja trigger variants (aliases, parens, is containing, .find, .get, loop var) are caught
    public static void RedTeam028_RT03_JinjaTriggerVariantsCaught()
    {
        CheckResult Tpl(string dir, string tpl)
        {
            var w = Tiny();
            SetTemplate(w, tpl);
            return One(RunCheck(SaveTiny(dir, writer: w), Opt()), "template");
        }
        foreach (var bad in new[]
        {
            ChatMl + "{% set c = message.content %}{% if 'secret' in c %}{{ 'x' }}{% endif %}\n",
            ChatMl + "{% if 'secret' in (message.content) %}{{ 'x' }}{% endif %}\n",
            ChatMl + "{% if message.content is containing 'secret' %}{{ 'x' }}{% endif %}\n",
            ChatMl + "{% if message.content.find('secret') >= 0 %}{{ 'x' }}{% endif %}\n",
            ChatMl + "{% if 'secret' in message.get('content', '') %}{{ 'x' }}{% endif %}\n",
            "{% for msg in messages %}{% if 'secret' in msg.content %}{{ 'x' }}{% endif %}{{ msg.content }}{% endfor %}\n",
        })
        {
            var r = Tpl("rt03-bad-" + Math.Abs(bad.GetHashCode()), bad);
            Eq(CheckStatus.Warning, r.Status, "must flag variant: " + bad + " -> " + r.Reason);
        }
        // Clean Qwen3-style alias + '</think>' delimiter stays GOOD
        var cleanAlias = Tpl("rt03-clean-alias", ChatMl + "{%- set content = message.content %}{%- if '</think>' in content %}{%- set content = content.split('</think>')[-1] %}{%- endif %}\n");
        Eq(CheckStatus.Good, cleanAlias.Status, "clean alias '</think>' must stay GOOD: " + cleanAlias.Reason);
    }

    // RT-04: --online HTTP hardening (HTTPS-only non-loopback, no redirects, response size cap, strict repo IDs, no ForceGood downgrade)
    public static void RedTeam028_RT04_OnlineHttpAndHubHardening()
    {
        // HTTPS enforcement
        HttpHubClient.ValidateHubUrl("https://huggingface.co");
        HttpHubClient.ValidateHubUrl("http://127.0.0.1:8080");
        HttpHubClient.ValidateHubUrl("http://localhost:9000");
        bool threw = false;
        try { HttpHubClient.ValidateHubUrl("http://evil.example.com"); } catch (ArgumentException) { threw = true; }
        True(threw, "non-loopback http --hub-url rejected");
        Eq(3, CheckCli(null, null, "check", "--hub-url", "http://evil.example.com", "--online", "missing.gguf").Code, "CLI rejects http hub-url");

        // Redirect rejection + response size cap against a real loopback socket
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serverTask = Task.Run(() =>
        {
            for (int reqIdx = 0; reqIdx < 2; reqIdx++)
            {
                using var client = listener.AcceptTcpClient();
                using var stream = client.GetStream();
                var reqBuf = new byte[1024];
                _ = stream.Read(reqBuf, 0, reqBuf.Length);
                var reqText = Encoding.ASCII.GetString(reqBuf);
                if (reqText.Contains("/redir", StringComparison.Ordinal))
                {
                    var resp = "HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:" + port + "/target\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                    stream.Write(Encoding.ASCII.GetBytes(resp));
                }
                else
                {
                    var bigBody = new string('A', 4096);
                    var resp = "HTTP/1.1 200 OK\r\nContent-Length: " + bigBody.Length + "\r\nConnection: close\r\n\r\n" + bigBody;
                    stream.Write(Encoding.ASCII.GetBytes(resp));
                }
            }
        });
        using (var hub = new HttpHubClient(timeoutSeconds: 5, maxResponseBytes: 2048))
        {
            var r1 = hub.Get("http://127.0.0.1:" + port + "/redir", CancellationToken.None);
            True(!r1.Ok && r1.Status == 302, "redirect not followed: " + r1.Error);
            var r2 = hub.Get("http://127.0.0.1:" + port + "/big", CancellationToken.None);
            True(!r2.Ok && (r2.Error?.Contains("too large", StringComparison.OrdinalIgnoreCase) ?? false), "oversized response rejected: " + r2.Error);
        }
        serverTask.Wait(3000);

        // Template WARNING is NOT downgraded to GOOD even if remote hub matches it
        var w = Tiny();
        var trigTpl = ChatMl + "{% if 'secret' in message.content %}{{ 'x' }}{% endif %}\n";
        SetTemplate(w, trigTpl);
        w.Str("general.base_model.0.repo_url", "https://huggingface.co/Org/Model");
        var fakeHub = new FakeHub();
        fakeHub.Gets["/Org/Model/resolve/main/tokenizer_config.json"] = new HubGet { Ok = true, Status = 200, Body = JsonSerializer.Serialize(new { chat_template = trigTpl }) };
        var o = Opt(hub: fakeHub);
        o.Online = true;
        var res = One(RunCheck(SaveTiny("rt04-no-downgrade", writer: w), o), "template");
        Eq(CheckStatus.Warning, res.Status, "remote match must not downgrade WARNING to GOOD: " + res.Reason);
    }

    // RT-05: Plain offline file check skips local Ollama HTTP and loader subprocesses
    public static void RedTeam028_RT05_OfflineCheckSkipsLocalProbes()
    {
        var path = SaveTiny("rt05-offline");
        var report = ModelChecker.Run(path, new CheckOptions { NoLedger = true }, null, CancellationToken.None);
        var load = One(report, "load");
        Eq(CheckStatus.Good, load.Status, load.Reason);
        True(load.Details.Any(d => d.Contains("probes were skipped", StringComparison.OrdinalIgnoreCase)), string.Join(" | ", load.Details));
    }

    // RT-06: Ledger size cap (>16 MB refused without overwriting)
    public static void RedTeam028_RT06_LedgerSizeCap()
    {
        var dir = Dir("rt06-ledger");
        var ledgerPath = Path.Combine(dir, "big-ledger.json");
        using (var fs = File.Create(ledgerPath)) fs.SetLength(17L * 1024 * 1024);
        var o = Opt();
        o.NoLedger = false;
        o.LedgerPath = ledgerPath;
        var src = One(RunCheck(SaveTiny("rt06-model"), o), "source");
        True(src.Details.Any(d => d.Contains("too large", StringComparison.OrdinalIgnoreCase)) || src.Reason.Contains("too large", StringComparison.OrdinalIgnoreCase), src.Reason + " | " + string.Join(" | ", src.Details));
        Eq(17L * 1024 * 1024, new FileInfo(ledgerPath).Length, "oversized ledger not overwritten");
    }

    // RT-08: Ollama manifest digest strict hex & hf.co traversal rejection
    public static void RedTeam028_RT08_OllamaDigestAndPathTraversalRejected()
    {
        True(!OllamaModels.TryMap("hf.co/user/../evil:latest", out _, out _, out _), "hf.co .. rejected");
        True(!OllamaModels.TryMap("hf.co/user/repo:../bad", out _, out _, out _), "hf.co tag .. rejected");
        True(!OllamaModels.TryMap("..:latest", out _, out _, out _), "plain .. rejected");
        True(OllamaModels.TryMap("hf.co/org/model:Q4_K_M", out _, out _, out _), "valid hf.co accepted");

        var root = Dir("rt08-ollama");
        var mpath = Path.Combine(root, "manifests", "registry.ollama.ai", "library", "evil", "latest");
        Directory.CreateDirectory(Path.GetDirectoryName(mpath)!);
        File.WriteAllText(mpath, "{\"layers\":[{\"mediaType\":\"application/vnd.ollama.image.model\",\"digest\":\"sha256:../../outside\"}]}");
        bool threw = false;
        try { OllamaModels.Resolve(new CheckOptions { OllamaName = "evil:latest", OllamaModelsDir = root }); }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException) { threw = true; }
        True(threw, "non-hex traversal digest rejected");
    }

    // RT-09: Appended payload hidden behind >64 KB of zero padding is caught
    public static void RedTeam028_RT09_ZeroPaddedTrailingPayloadCaught()
    {
        var dir = Dir("rt09-trailing");
        var p = Path.Combine(dir, "padded.gguf");
        var good = Fixtures.Good().Build();
        var pad = new byte[128 * 1024]; // 128 KB of zeros (> old 64 KB cap)
        var payload = new byte[] { (byte)'M', (byte)'Z', 0x90, 0x00, 0x03, 0x00 };
        using (var fs = File.Create(p))
        {
            fs.Write(good);
            fs.Write(pad);
            fs.Write(payload);
        }
        var r = HealthScanner.Scan(p, new ScanOptions());
        Eq(Verdict.Bad, r.Verdict, "zero-padded MZ payload must be BAD");
        True(r.Findings.Any(f => f.Code == "trailing-payload"), "trailing-payload finding present");
    }

    // RT-10: Lookup-table skips/unsupported types are noted explicitly, never silently ignored
    public static void RedTeam028_RT10_LookupTableSkipIsNoted()
    {
        var w = Tiny();
        // Add a Q8_0 rope_factors tensor (unsupported float lookup-table type -> must record a 'not checked' note)
        var q8Block = new byte[34];
        q8Block[0] = 0x00; q8Block[1] = 0x3C; // F16 1.0 scale
        w.Add("rope_factors_long.weight", GgmlTypes.Q8_0, new ulong[] { 32 }, q8Block);
        var settings = One(RunCheck(SaveTiny("rt10-lut-skip", writer: w), Opt()), "settings");
        True(settings.Details.Any(d => d.Contains("rope_factors_long.weight", StringComparison.Ordinal) && d.Contains("not checked", StringComparison.OrdinalIgnoreCase)),
            "skipped lookup table must be noted in details: " + string.Join(" | ", settings.Details));
    }

    // RT-11: Dynamic Markdown fence prevents breakout when template contains triple backticks
    public static void RedTeam028_RT11_DynamicMarkdownFence()
    {
        var w = Tiny();
        SetTemplate(w, ChatMl + "```\n![evil](https://evil.test/x.png)\n```\n");
        var report = RunCheck(SaveTiny("rt11-fence", writer: w), Opt());
        var md = CheckReportWriter.Markdown(report, "brainscan 0.2.11");
        True(md.Contains("````text", StringComparison.Ordinal), "uses 4-backtick fence when template contains 3 backticks");
    }

    // RT-12: OutputGuard --force refuses overwriting unrelated non-report files
    public static void RedTeam028_RT12_OutputGuardRefusesUnrelatedOverwrite()
    {
        var dir = Dir("rt12-guard");
        var modelDir = Dir("rt12-model");
        var unrelated = Path.Combine(dir, "notes.txt");
        File.WriteAllText(unrelated, "Important personal notes, not a Brain Scan report.");
        var err = OutputGuard.Check(unrelated, new[] { Path.Combine(modelDir, "m.gguf") }, force: true);
        True(err is not null && err.Contains("unrelated file", StringComparison.OrdinalIgnoreCase), "unrelated overwrite refused: " + err);

        var legit = Path.Combine(dir, "scan-report.md");
        File.WriteAllText(legit, "# Brain Scan report\n\nTool: brainscan 0.2.11\n");
        Eq((string?)null, OutputGuard.Check(legit, new[] { Path.Combine(modelDir, "m.gguf") }, force: true), "legit Brain Scan report overwrite allowed with --force");
    }

    // Added scope: --pause flag in --help and accepted cleanly + Explorer context-menu scripts present
    public static void RedTeam028_PauseFlagAndContextMenuScripts()
    {
        var (code, helpOut, _) = Cli("--help");
        Eq(0, code, "help exit 0");
        True(helpOut.Contains("--pause", StringComparison.Ordinal), "--pause documented in --help");
        True(helpOut.Contains("--no-banner", StringComparison.Ordinal), "--no-banner documented in --help");
        var (pCode, pOut, _) = Cli("--pause", "--version");
        Eq(0, pCode, "--pause accepted in CliApp");
        True(pOut.Contains("0.2.11", StringComparison.Ordinal), "version printed");

        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var inst = Path.Combine(root, "installer", "install-context-menu.ps1");
        var uninst = Path.Combine(root, "installer", "uninstall-context-menu.ps1");
        if (File.Exists(inst))
        {
            var instText = File.ReadAllText(inst);
            True(instText.Contains("HKCU:\\Software\\Classes\\SystemFileAssociations\\.gguf\\shell\\BrainScan", StringComparison.Ordinal), ".gguf menu key");
            True(instText.Contains("HKCU:\\Software\\Classes\\Directory\\shell\\BrainScan", StringComparison.Ordinal), "Directory menu key");
            True(instText.Contains("HKCU:\\Software\\Classes\\Directory\\Background\\shell\\BrainScan", StringComparison.Ordinal), "Background menu key");
            True(instText.Contains("conhost.exe", StringComparison.Ordinal) && !instText.Contains("cmd.exe /", StringComparison.OrdinalIgnoreCase), "direct conhost without cmd.exe injection surface");
            True(File.Exists(uninst), "uninstall-context-menu.ps1 exists");
        }
    }
}