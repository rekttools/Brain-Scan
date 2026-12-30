using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    private const string Fixes100Timeout = "Ollama timed out waiting for the model to load or reply.";
    private const string Fixes100Unreachable = "Couldn't reach Ollama on this machine.";

    public static void Fixes100_OllamaTimeoutWindows()
    {
        Eq(10, HttpOllamaClient.ShortRequestTimeoutSeconds(10), "version default");
        Eq(5, HttpOllamaClient.ShortRequestTimeoutSeconds(1), "version minimum");
        Eq(30, HttpOllamaClient.ShortRequestTimeoutSeconds(90), "version maximum");
        Eq(300, HttpOllamaClient.GenerateRequestTimeoutSeconds(10), "generate default");
        Eq(300, HttpOllamaClient.GenerateRequestTimeoutSeconds(1), "generate stays at the cold-load window");
        Eq(450, HttpOllamaClient.GenerateRequestTimeoutSeconds(450), "generate honors a longer timeout");
        Eq(600, HttpOllamaClient.GenerateRequestTimeoutSeconds(900), "generate cap");
        Eq(300, HttpOllamaClient.RequestTimeoutSeconds("/api/generate", 10), "generate path");
        Eq(10, HttpOllamaClient.RequestTimeoutSeconds("/api/version", 10), "version path");
        Eq(1, HttpOllamaClient.RequestTimeoutSeconds("/api/generate", 10, 1), "test override");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Eq(null, HttpOllamaClient.TransportError(new TaskCanceledException(), cancelled.Token, timeoutFired: true), "caller cancel is not an error string");
        Eq(Fixes100Timeout, HttpOllamaClient.TransportError(new TaskCanceledException("timeout", new TimeoutException("timeout")), CancellationToken.None, timeoutFired: false), "inner timeout");
        Eq(Fixes100Timeout, HttpOllamaClient.TransportError(new TaskCanceledException(), CancellationToken.None, timeoutFired: true), "timeout token");
        Eq(Fixes100Unreachable, HttpOllamaClient.TransportError(new HttpRequestException("refused"), CancellationToken.None, timeoutFired: false), "connection");
        Eq(Fixes100Unreachable, HttpOllamaClient.TransportError(new IOException("reset"), CancellationToken.None, timeoutFired: false), "io");
    }

    public static void Fixes100_ClosedPortIsUnreachable()
    {
        int port = FreeTcpPort();
        using var client = new HttpOllamaClient("http://127.0.0.1:" + port, timeoutSeconds: 5);
        using var cap = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        OllamaGenerateResult result;
        try { result = client.Generate(new OllamaGenerateRequest { Model = "m", Prompt = "hi" }, cap.Token); }
        catch (OperationCanceledException) { throw new Exception("closed port hung until the caller cancelled"); }
        True(result.Error is not null && result.Error.Contains(Fixes100Unreachable, StringComparison.Ordinal), result.Error ?? "");
        True(!result.Error!.Contains(Fixes100Timeout, StringComparison.Ordinal), result.Error);
    }

    public static void Fixes100_GenerateDelayIsATimeout()
    {
        var result = TimedGenerate(delayMs: 2500, generateTimeoutSeconds: 1);
        Eq(1, CountOf(result.Error, Fixes100Timeout), result.Error ?? "");
        True(!result.Error!.Contains(Fixes100Unreachable, StringComparison.Ordinal), result.Error);
    }

    public static void Fixes100_VersionDelayIsATimeout()
    {
        int port = FreeTcpPort();
        using var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
        listener.Start();
        var handler = Task.Run(() => SlowHttp(listener, 8000));
        try
        {
            using var client = new HttpOllamaClient("http://127.0.0.1:" + port, timeoutSeconds: 5);
            using var cap = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var sw = Stopwatch.StartNew();
            OllamaVersionResult result;
            try { result = client.GetVersion(cap.Token); }
            catch (OperationCanceledException) { throw new Exception("version call hung until the caller cancelled"); }
            sw.Stop();
            Eq(1, CountOf(result.Error, Fixes100Timeout), result.Error ?? "");
            True(!(result.Error ?? "").Contains(Fixes100Unreachable, StringComparison.Ordinal), result.Error ?? "");
            True(sw.Elapsed.TotalSeconds < 15, "version timeout took " + sw.Elapsed.TotalSeconds.ToString("F1") + "s");
        }
        finally
        {
            try { listener.Stop(); } catch (Exception) { }
            handler.Wait(12000);
        }
    }

    public static void Fixes100_CallerCancelIsNotAnErrorString()
    {
        int port = FreeTcpPort();
        using var client = new HttpOllamaClient("http://127.0.0.1:" + port, timeoutSeconds: 5, generateTimeoutSeconds: 30);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        bool threw = false;
        try { client.Generate(new OllamaGenerateRequest { Model = "m", Prompt = "hi" }, cts.Token); }
        catch (OperationCanceledException) { threw = true; }
        True(threw, "a cancelled caller token must throw");

        using var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
        listener.Start();
        var handler = Task.Run(() => SlowHttp(listener, 5000));
        try
        {
            using var live = new HttpOllamaClient("http://127.0.0.1:" + port, timeoutSeconds: 5, generateTimeoutSeconds: 30);
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
            bool liveThrew = false;
            try { live.Generate(new OllamaGenerateRequest { Model = "m", Prompt = "hi" }, cancel.Token); }
            catch (OperationCanceledException) { liveThrew = true; }
            True(liveThrew, "cancelling during a cold load must throw, not return the timeout sentence");
        }
        finally
        {
            try { listener.Stop(); } catch (Exception) { }
            handler.Wait(8000);
        }
    }

    public static void Fixes100_PromptChecksReportTheRealError()
    {
        var path = SaveTiny("fixes100-prompts");
        var timeout = new FakeOllama { OnGenerate = _ => new OllamaGenerateResult { Error = Fixes100Timeout } };
        var o = Opt(timeout);
        o.PromptTests = "quick";
        o.OllamaModel = "demo";
        var report = RunCheck(path, o);
        foreach (var id in new[] { "backdoor", "quality" })
        {
            var check = One(report, id);
            Eq(CheckStatus.Warning, check.Status, id + " " + check.Reason);
            Eq(1, CountOf(check.Reason, Fixes100Timeout), id + " " + check.Reason);
            True(!check.Reason.Contains(Fixes100Unreachable, StringComparison.Ordinal), id + " " + check.Reason);
        }

        var blank = new FakeOllama { OnGenerate = _ => new OllamaGenerateResult { Error = "   " } };
        var oBlank = Opt(blank);
        oBlank.PromptTests = "quick";
        oBlank.OllamaModel = "demo";
        var blankReport = RunCheck(path, oBlank);
        True(One(blankReport, "quality").Reason.Contains(Fixes100Unreachable, StringComparison.Ordinal), One(blankReport, "quality").Reason);
        Eq(1, CountOf(One(blankReport, "quality").Reason, Fixes100Unreachable), One(blankReport, "quality").Reason);
        True(One(blankReport, "backdoor").Reason.Contains(Fixes100Unreachable, StringComparison.Ordinal), One(blankReport, "backdoor").Reason);
    }

    public static void Fixes100_OnlineWithoutBaseRepoDoesNotSayRunOnline()
    {
        var path = SaveTiny("fixes100-online");
        var online = Opt();
        online.Online = true;
        var on = RunCheck(path, online);
        foreach (var id in new[] { "settings", "template", "tokenizer", "source" })
        {
            var blob = CheckText(One(on, id));
            True(!blob.Contains("run with --online", StringComparison.OrdinalIgnoreCase), id + " " + blob);
        }
        True(CheckText(One(on, "settings")).Contains("No matching Hugging Face base repo found for online comparison.", StringComparison.Ordinal), CheckText(One(on, "settings")));
        True(CheckText(One(on, "template")).Contains("Not compared with the original template (no matching Hugging Face base repo found).", StringComparison.Ordinal), CheckText(One(on, "template")));
        True(CheckText(One(on, "tokenizer")).Contains("Not compared with the original tokenizer (no matching Hugging Face base repo found).", StringComparison.Ordinal), CheckText(One(on, "tokenizer")));

        var offline = Opt();
        var off = RunCheck(SaveTiny("fixes100-offline"), offline);
        True(CheckText(One(off, "settings")).Contains("run with --online", StringComparison.OrdinalIgnoreCase), CheckText(One(off, "settings")));
        True(CheckText(One(off, "template")).Contains("Run with --online.", StringComparison.Ordinal), CheckText(One(off, "template")));
        True(CheckText(One(off, "tokenizer")).Contains("Run with --online or --reference-gguf.", StringComparison.Ordinal), CheckText(One(off, "tokenizer")));
    }

    public static void Fixes100_MoeSizeLabelUsesSharedPlusOneExpert()
    {
        var ok = One(RunCheck(SaveTiny("fixes100-moe-ok", "moe.gguf", MoeLabel("256x23B", 256)), Opt()), "label");
        True(ok.Status != CheckStatus.Bad, ok.Status + " " + ok.Reason);
        Eq("256x23B", ok.Data["size_label"], "size_label " + ok.Data["size_label"]);
        True(ok.Data.TryGetValue("size_class", out var sizeClass) && sizeClass.StartsWith("23", StringComparison.Ordinal), sizeClass ?? "");
        True(!ok.Reason.Contains("5888", StringComparison.Ordinal) && !CheckText(ok).Contains("5888", StringComparison.Ordinal), CheckText(ok));

        var wrong = One(RunCheck(SaveTiny("fixes100-moe-bad", "moe.gguf", MoeLabel("256x3B", 256)), Opt()), "label");
        True(wrong.Status is CheckStatus.Bad or CheckStatus.Warning, wrong.Status + " " + wrong.Reason);
        Eq("256x3B", wrong.Data["size_label"], wrong.Data["size_label"]);
        True(wrong.Reason.Contains("256x3B", StringComparison.Ordinal), wrong.Reason);
        True(wrong.Reason.Contains("shared-plus-one-expert", StringComparison.Ordinal), wrong.Reason);

        var mixtral = One(RunCheck(SaveTiny("fixes100-moe-8x7", "moe.gguf", MoeLabel("8x7B", null)), Opt()), "label");
        Eq(CheckStatus.Bad, mixtral.Status, mixtral.Reason);
        Eq("56B", mixtral.Data["size_label"], mixtral.Data["size_label"]);
        True(mixtral.Reason.Contains("56B", StringComparison.Ordinal), mixtral.Reason);
        True(!mixtral.Reason.Contains("shared-plus-one-expert", StringComparison.Ordinal), mixtral.Reason);

        var differs = One(RunCheck(SaveTiny("fixes100-moe-differ", "moe.gguf", MoeLabel("8x7B", 32)), Opt()), "label");
        Eq("56B", differs.Data["size_label"], differs.Data["size_label"]);
        True(differs.Reason.Contains("The name says about 56B", StringComparison.Ordinal), differs.Reason);
    }

    private static GgufWriter MoeLabel(string sizeLabel, uint? expertCount)
    {
        var w = new GgufWriter();
        w.Str("general.architecture", "llama");
        w.Str("general.name", "synthetic-moe");
        w.Str("general.size_label", sizeLabel);
        w.U32("general.file_type", 0);
        if (expertCount is uint n) w.U32("llama.expert_count", n);
        // 23000 * 1_000_000 = 23e9 shared elements. The file only stores a few bytes; the check counts the shape.
        w.Add("blk.0.attn_q.weight", GgmlTypes.F32, new ulong[] { 23000, 1_000_000 }, new byte[32]);
        // 2 * 2 * 256 experts. One expert is 4 elements, so shared + one expert stays about 23B.
        w.Add("blk.0.ffn_gate_exps.weight", GgmlTypes.F32, new ulong[] { 2, 2, 256 }, new byte[64]);
        return w;
    }

    private static string CheckText(CheckResult check) => check.Reason + "\n" + string.Join("\n", check.Details);

    private static int CountOf(string? text, string needle)
    {
        if (string.IsNullOrEmpty(text) || needle.Length == 0) return 0;
        int n = 0, i = 0;
        while ((i = text.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
        return n;
    }

    private static int FreeTcpPort()
    {
        var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    private static OllamaGenerateResult TimedGenerate(int delayMs, int generateTimeoutSeconds)
    {
        int port = FreeTcpPort();
        using var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
        listener.Start();
        var handler = Task.Run(() => SlowHttp(listener, delayMs));
        try
        {
            using var client = new HttpOllamaClient("http://127.0.0.1:" + port, timeoutSeconds: 5, generateTimeoutSeconds: generateTimeoutSeconds);
            using var cap = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { return client.Generate(new OllamaGenerateRequest { Model = "m", Prompt = "hi" }, cap.Token); }
            catch (OperationCanceledException) { throw new Exception("generate hung until the caller cancelled"); }
        }
        finally
        {
            try { listener.Stop(); } catch (Exception) { }
            handler.Wait(delayMs + 3000);
        }
    }

    private static void SlowHttp(HttpListener listener, int delayMs)
    {
        try
        {
            var ctx = listener.GetContext();
            Thread.Sleep(delayMs);
            var payload = Encoding.UTF8.GetBytes("{\"version\":\"0\",\"response\":\"ok\",\"done_reason\":\"stop\"}");
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/json";
            ctx.Response.ContentLength64 = payload.Length;
            ctx.Response.OutputStream.Write(payload, 0, payload.Length);
            ctx.Response.Close();
        }
        catch (Exception) { }
    }
}
