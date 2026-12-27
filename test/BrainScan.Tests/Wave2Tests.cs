using System.Net;
using System.Net.Http;
using System.Text;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    private sealed class Wave2Handler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Handle { get; set; } = null!;
        public List<string> Urls { get; } = new();
        public List<string> Authorization { get; } = new();

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => Answer(request);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Answer(request));

        private HttpResponseMessage Answer(HttpRequestMessage request)
        {
            Urls.Add(request.RequestUri!.AbsoluteUri);
            Authorization.Add(request.Headers.TryGetValues("Authorization", out var values) ? string.Join(",", values) : "");
            return Handle(request);
        }
    }

    private static HttpResponseMessage Wave2Redirect(int code, string location)
    {
        var msg = new HttpResponseMessage((HttpStatusCode)code);
        msg.Headers.Location = new Uri(location);
        msg.Content = new ByteArrayContent(Array.Empty<byte>());
        return msg;
    }

    private static HttpResponseMessage Wave2Body(int code, string body)
    {
        var msg = new HttpResponseMessage((HttpStatusCode)code);
        msg.Content = new StringContent(body, Encoding.UTF8, "text/plain");
        return msg;
    }

    public static void Wave2_D1_AllowlistedHttpsRedirectSucceeds()
    {
        True(HubRedirectPolicy.HostAllowed("huggingface.co"), "huggingface.co");
        True(HubRedirectPolicy.HostAllowed("hf.co"), "hf.co");
        True(HubRedirectPolicy.HostAllowed("cdn-lfs.hf.co"), "cdn-lfs.hf.co");
        True(HubRedirectPolicy.HostAllowed("cdn-lfs-us-1.hf.co"), "cdn-lfs-us-1");
        True(HubRedirectPolicy.HostAllowed("cas-bridge.xethub.hf.co"), "cas-bridge");
        True(!HubRedirectPolicy.HostAllowed("not-huggingface.co"), "suffix needs a dot");
        True(!HubRedirectPolicy.HostAllowed("huggingface.co.evil.com"), "lookalike suffix");
        True(!HubRedirectPolicy.HostAllowed("evil.example"), "other host");

        var handler = new Wave2Handler();
        handler.Handle = req =>
        {
            var host = req.RequestUri!.IdnHost;
            if (host == "huggingface.co") return Wave2Redirect(307, "https://cdn-lfs.hf.co/org/repo/config.json");
            if (host == "cdn-lfs.hf.co") return Wave2Body(200, "{\"ok\":true}");
            return Wave2Body(500, "unexpected");
        };
        using (var hub = new HttpHubClient(handler, 5))
        {
            var got = hub.Get("https://huggingface.co/org/repo/resolve/main/config.json", CancellationToken.None);
            True(got.Ok && got.Status == 200 && got.Body == "{\"ok\":true}", "307 to cdn-lfs.hf.co: " + got.Error);
        }

        var bridge = new Wave2Handler();
        bridge.Handle = req => req.RequestUri!.IdnHost == "huggingface.co"
            ? Wave2Redirect(302, "https://cas-bridge.xethub.hf.co/org/repo/config.json")
            : Wave2Body(200, "bridge-ok");
        using (var hub = new HttpHubClient(bridge, 5))
        {
            var got = hub.Get("https://huggingface.co/org/repo/resolve/main/config.json", CancellationToken.None);
            True(got.Ok && got.Body == "bridge-ok", "302 to cas-bridge.xethub.hf.co: " + got.Error);
        }
    }

    public static void Wave2_D1_FiveHopsSucceedSixthIsRejected()
    {
        string[] urls =
        {
            "https://huggingface.co/org/repo/resolve/main/config.json",
            "https://cdn-lfs.hf.co/a",
            "https://cdn-lfs-us-1.hf.co/b",
            "https://cas-bridge.xethub.hf.co/c",
            "https://hf.co/org/repo/resolve/main/config.json",
            "https://cdn-lfs.hf.co/final",
        };
        var handler = new Wave2Handler();
        handler.Handle = req =>
        {
            int i = Array.IndexOf(urls, req.RequestUri!.AbsoluteUri);
            if (i >= 0 && i < urls.Length - 1) return Wave2Redirect(307, urls[i + 1]);
            return Wave2Body(200, "landed");
        };
        using (var hub = new HttpHubClient(handler, 5))
        {
            var got = hub.Get(urls[0], CancellationToken.None);
            True(got.Ok && got.Body == "landed", "five allowlisted hops: " + got.Error);
            Eq(urls.Length, handler.Urls.Count, "one request per hop");
        }

        var loop = new Wave2Handler();
        loop.Handle = req => Wave2Redirect(307, req.RequestUri!.AbsoluteUri.Contains("cdn-lfs.hf.co", StringComparison.Ordinal)
            ? "https://huggingface.co/again"
            : "https://cdn-lfs.hf.co/again");
        using (var hub = new HttpHubClient(loop, 5))
        {
            var got = hub.Get("https://huggingface.co/start", CancellationToken.None);
            True(!got.Ok && got.Status == 307, "sixth redirect keeps 307: " + got.Status + " " + got.Error);
            True(got.Error!.Contains("Too many redirects.", StringComparison.Ordinal), got.Error);
            Eq(6, loop.Urls.Count, "stops at hop limit");
        }
    }

    public static void Wave2_D1_RejectsDowngradePrivateAndOffAllowlist()
    {
        var current = new Uri("https://huggingface.co/org/repo/config.json");
        var blocked = new[]
        {
            "http://cdn-lfs.hf.co/x",
            "https://evil.example/x",
            "https://127.0.0.1/x",
            "https://10.1.2.3/x",
            "https://169.254.1.1/x",
            "https://[fe80::1]/x",
            "http://127.0.0.1/target",
        };
        foreach (var loc in blocked)
        {
            True(!HubRedirectPolicy.TryGetNext(current, new Uri(loc), out _, out var why), "policy should reject " + loc);
            True(why.Length > 0, "reason for " + loc);
        }

        var handler = new Wave2Handler();
        handler.Handle = req =>
        {
            if (req.RequestUri!.Scheme == "https" && req.RequestUri.IdnHost == "huggingface.co")
                return Wave2Redirect(307, "http://cdn-lfs.hf.co/secret");
            return Wave2Body(200, "FORBIDDEN-BODY");
        };
        using (var hub = new HttpHubClient(handler, 5))
        {
            var got = hub.Get("https://huggingface.co/org/repo/config.json", CancellationToken.None);
            True(!got.Ok && got.Status == 307, "downgrade status stays 307: " + got.Status + " " + got.Error);
            True(got.Error!.Contains("downgrade", StringComparison.OrdinalIgnoreCase), got.Error);
            True(got.Body is null || !got.Body.Contains("FORBIDDEN-BODY", StringComparison.Ordinal), "forbidden body was not returned");
            Eq(1, handler.Urls.Count, "did not request the HTTP target");
        }

        var evil = new Wave2Handler();
        evil.Handle = req => req.RequestUri!.IdnHost == "huggingface.co"
            ? Wave2Redirect(302, "https://evil.example/secret")
            : Wave2Body(200, "FORBIDDEN-BODY");
        using (var hub = new HttpHubClient(evil, 5))
        {
            var got = hub.Get("https://huggingface.co/org/repo/config.json", CancellationToken.None);
            True(!got.Ok && got.Status == 302, "off-allowlist status stays 302: " + got.Error);
            True(got.Body is null || !got.Body.Contains("FORBIDDEN-BODY", StringComparison.Ordinal), "evil body was not returned");
            Eq(1, evil.Urls.Count, "did not request evil.example");
        }
    }

    public static void Wave2_D1_StripsAuthorizationOnHostChange()
    {
        var handler = new Wave2Handler();
        handler.Handle = req => req.RequestUri!.IdnHost == "huggingface.co"
            ? Wave2Redirect(307, "https://cdn-lfs.hf.co/file")
            : Wave2Body(200, "ok");
        using var hub = new HttpHubClient(handler, 5);
        hub.SetDefaultHeaderForTests("Authorization", "Bearer secret");
        var got = hub.Get("https://huggingface.co/org/repo/config.json", CancellationToken.None);
        True(got.Ok, got.Error ?? "redirect failed");
        Eq(2, handler.Authorization.Count, "two hops");
        True(handler.Authorization[0].Contains("secret", StringComparison.Ordinal), "first hop keeps the header");
        Eq("", handler.Authorization[1], "second hop drops Authorization");
    }

    public static void Wave2_D1_FailedOnlineFetchIsNotGood()
    {
        var w = Tiny();
        w.Str("general.base_model.0.repo_url", "https://huggingface.co/Org/Model");
        var o = Opt(hub: new FakeHub());
        o.Online = true;
        var report = RunCheck(SaveTiny("wave2-online-fail", writer: w), o);
        foreach (var id in new[] { "settings", "tokenizer", "template" })
        {
            var check = One(report, id);
            True(check.Status != CheckStatus.Good, id + " stayed good: " + check.Reason);
            True(check.Reason.Contains("The online reference could not be fetched:", StringComparison.Ordinal), id + " " + check.Reason);
        }
        True(report.Overall != CheckStatus.Good, "overall stayed good");
        var text = CheckReportWriter.Text(report, true, false);
        foreach (var title in new[] { "Settings", "Tokenizer", "Chat template" })
        {
            var line = text.Split('\n').First(l => l.Contains(title, StringComparison.Ordinal));
            True(!line.Contains("[GOOD]", StringComparison.Ordinal), title + " line is good: " + line);
        }
        True(text.Contains("[GOOD]", StringComparison.Ordinal), "file health can stay good");
    }

    public static void Wave2_D3_ReassuringLinesFollowStatus()
    {
        var good = CheckReportWriter.Text(RunCheck(SaveTiny("wave2-d3-good"), Opt()), true, false);
        True(good.Contains("Chat template looks ordinary", StringComparison.Ordinal), "good template line");
        True(good.Contains("The label matches what is inside.", StringComparison.Ordinal), "good label line");

        var warned = Tiny();
        SetTemplate(warned, ChatMl + "See https://example.com for notes.\n");
        var warnReport = RunCheck(SaveTiny("wave2-d3-warn", writer: warned), Opt());
        Eq(CheckStatus.Warning, One(warnReport, "template").Status, One(warnReport, "template").Reason);
        var warnText = CheckReportWriter.Text(warnReport, true, false);
        True(!warnText.Contains("Chat template looks ordinary", StringComparison.Ordinal), "warning hides the all-clear template line");

        var bad = Tiny();
        bad.Kv.RemoveAll(kv => kv.Key == "general.file_type");
        bad.U32("general.file_type", 17);
        var badReport = RunCheck(SaveTiny("wave2-d3-bad", writer: bad), Opt());
        Eq(CheckStatus.Bad, One(badReport, "label").Status, One(badReport, "label").Reason);
        var badText = CheckReportWriter.Text(badReport, true, false);
        True(!badText.Contains("The label matches what is inside.", StringComparison.Ordinal), "bad hides the all-clear label line");
    }

    private static string Wave2Norm(string path) => path.Replace('\\', '/');

    private static IReadOnlyList<string> Wave2Discover(
        IReadOnlyDictionary<string, string> files,
        string? env,
        string? home,
        bool linuxDefaults,
        bool probe,
        string? over = null)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in files) map[Wave2Norm(kv.Key)] = kv.Value;
        return SystemdModels.Discover(
            over,
            env,
            home,
            path => map.TryGetValue(Wave2Norm(path), out var text) ? text : null,
            dir =>
            {
                var prefix = Wave2Norm(dir).TrimEnd('/') + "/";
                return map.Keys
                    .Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && k.EndsWith(".conf", StringComparison.Ordinal))
                    .OrderBy(Path.GetFileName, StringComparer.Ordinal)
                    .ToList();
            },
            linuxDefaults,
            probe);
    }

    public static void Wave2_D5_SystemdEnvironmentParsing()
    {
        Eq("/var/lib/ollama/models", SystemdModels.ApplyText(null, "Environment=OLLAMA_MODELS=/var/lib/ollama/models\n", null), "unquoted");
        Eq("/path/with spaces", SystemdModels.ApplyText(null, "Environment=OLLAMA_MODELS=\"/path/with spaces\"\n", null), "quoted value");
        Eq("/path/with spaces", SystemdModels.ApplyText(null, "Environment=\"A=1\" \"OLLAMA_MODELS=/path/with spaces\"\n", null), "multiple vars");
        Eq("/second", SystemdModels.ApplyText("/first", "Environment=OLLAMA_MODELS=/second\n", null), "later assignment wins");

        var envFile = "export OLLAMA_MODELS=/from-file\n# comment\nOTHER=1\n";
        string? Read(string path) => path == "/etc/ollama/models.env" ? envFile : null;
        Eq("/from-file", SystemdModels.ApplyText(null, "Environment=OLLAMA_MODELS=/from-env\nEnvironmentFile=/etc/ollama/models.env\n", Read), "file after assignment");
        Eq("/from-env-after", SystemdModels.ApplyText(null, "EnvironmentFile=-/etc/ollama/models.env\nEnvironment=OLLAMA_MODELS=/from-env-after\n", Read), "assignment after file");
        True(!SystemdModels.IsSafeEnvPath("models"), "relative rejected");
        True(!SystemdModels.IsSafeEnvPath("/etc/../secret"), "parent segment rejected");
        True(SystemdModels.IsSafeEnvPath("/var/lib/ollama/my models"), "absolute path with spaces");
    }

    public static void Wave2_D5_DropInPrecedenceAndMissingFiles()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["/usr/lib/systemd/system/ollama.service"] = "Environment=OLLAMA_MODELS=/from-usr\n",
            ["/lib/systemd/system/ollama.service"] = "Environment=OLLAMA_MODELS=/from-lib\n",
            ["/etc/systemd/system/ollama.service"] = "Environment=OLLAMA_MODELS=/from-etc\n",
            ["/etc/systemd/system/ollama.service.d/10-a.conf"] = "Environment=OLLAMA_MODELS=/from-10\n",
            ["/etc/systemd/system/ollama.service.d/20-b.conf"] = "Environment=OLLAMA_MODELS=/from-20\n",
            ["C:/home/tester/.config/systemd/user/ollama.service"] = "Environment=OLLAMA_MODELS=/from-user\n",
            ["C:/home/tester/.config/systemd/user/ollama.service.d/50-user.conf"] = "Environment=OLLAMA_MODELS=/from-user-drop\n",
        };
        var roots = Wave2Discover(files, "/from-env", "C:/home/tester", true, true);
        Eq("/from-env", roots[0], "env first");
        Eq("/from-user-drop", roots[1], "last systemd value");
        True(!roots.Contains("/from-usr") && !roots.Contains("/from-10") && !roots.Contains("/from-user"), "earlier systemd paths are not searched");
        True(roots.Any(r => Wave2Norm(r) == "C:/home/tester/.ollama/models"), "home models dir");
        True(roots.Contains("/usr/share/ollama/.ollama/models"), "linux default 1");
        True(roots.Contains("/var/lib/ollama/.ollama/models"), "linux default 2");
        True(roots.Contains("/var/lib/ollama/models"), "linux default 3");

        var systemOnly = new Dictionary<string, string>(files, StringComparer.Ordinal);
        systemOnly.Remove("C:/home/tester/.config/systemd/user/ollama.service");
        systemOnly.Remove("C:/home/tester/.config/systemd/user/ollama.service.d/50-user.conf");
        var mid = Wave2Discover(systemOnly, null, "C:/home/tester", false, true);
        Eq("/from-20", mid[0], "drop-in 20-b beats 10-a, /etc, and /usr/lib");

        var missing = Wave2Discover(new Dictionary<string, string>(), null, "C:/home/tester", true, true);
        Eq(4, missing.Count, "missing units still list the standard dirs");
        True(missing.Any(r => Wave2Norm(r) == "C:/home/tester/.ollama/models"), "home remains");

        var over = Wave2Discover(files, "/from-env", "C:/home/tester", true, true, "D:/only");
        Eq(1, over.Count, "override is the only directory");
        Eq("D:/only", over[0], "override path");
    }

    public static void Wave2_D5_ReadCapAndSearchedPaths()
    {
        var dir = Dir("wave2-systemd-cap");
        var big = Path.Combine(dir, "big.service");
        File.WriteAllBytes(big, new byte[SystemdModels.MaxFileBytes + 1]);
        Eq(null, SystemdModels.ReadCapped(big), "oversized unit is ignored");
        Eq(null, SystemdModels.ReadCapped(Path.Combine(dir, "missing.service")), "missing unit is ignored");
        var small = Path.Combine(dir, "ok.service");
        File.WriteAllText(small, "Environment=OLLAMA_MODELS=/opt/ollama/models\n");
        True(SystemdModels.ReadCapped(small)!.Contains("OLLAMA_MODELS", StringComparison.Ordinal), "small unit is read");

        var models = Dir("wave2-missing-model");
        var opt = new CheckOptions { OllamaName = "ghost:latest", OllamaModelsDir = models, NoLedger = true };
        try
        {
            OllamaModels.Resolve(opt);
            throw new Exception("missing model did not throw");
        }
        catch (FileNotFoundException ex)
        {
            True(ex.Message.Contains("Searched:", StringComparison.Ordinal), ex.Message);
            True(ex.Message.Contains(models, StringComparison.Ordinal), ex.Message);
            True(ex.Message.Contains("ghost:latest", StringComparison.Ordinal), ex.Message);
        }
        True(OllamaModels.NotFoundMessage("ghost:latest", new[] { models }).Contains("Searched: " + models, StringComparison.Ordinal), "message lists the directory");
    }

    public static void Wave2_D7_HelpEndsWithNewline()
    {
        var (code, stdout, _) = Cli("--help");
        Eq(0, code, "help exit");
        True(stdout.EndsWith("\n", StringComparison.Ordinal), "help ends with a newline");
        True(stdout.Contains("up to date.", StringComparison.Ordinal), "help text");
        var (checkCode, checkOut, _) = Cli("check", "--help");
        Eq(0, checkCode, "check --help exit");
        True(checkOut.EndsWith("\n", StringComparison.Ordinal), "check --help ends with a newline");
    }

    public static void Wave2_D8_MetadataLinesPrintOnce()
    {
        var w = Tiny();
        w.Str("general.organization", "Org");
        w.Str("general.license", "mit");
        w.Str("general.base_model.0.name", "Base");
        w.Str("general.base_model.0.organization", "Org");
        w.Str("general.base_model.0.repo_url", "https://huggingface.co/Org/Base");
        var text = CheckReportWriter.Text(RunCheck(SaveTiny("wave2-d8", writer: w), Opt()), true, false);
        foreach (var line in new[]
        {
            "general.organization: Org",
            "general.license: mit",
            "general.base_model.0.name: Base",
            "general.base_model.0.organization: Org",
            "general.base_model.0.repo_url: https://huggingface.co/Org/Base",
        })
            Eq(1, CountOf(text, line), line);
    }

    public static void Wave2_D4_ContextMenuChecksParentExeFirst()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "installer", "install-context-menu.ps1"))) root = root.Parent;
        if (root is null) throw new Exception("install-context-menu.ps1 not found");
        var text = File.ReadAllText(Path.Combine(root.FullName, "installer", "install-context-menu.ps1"));
        int at = text.IndexOf("$candidates", StringComparison.Ordinal);
        var slice = text[at..];
        int parent = slice.IndexOf("\"brainscan.exe\"", StringComparison.Ordinal);
        int nested = slice.IndexOf("win-x64\\brainscan.exe", StringComparison.Ordinal);
        int tools = slice.IndexOf("C:\\Tools\\BrainScan\\brainscan.exe", StringComparison.Ordinal);
        True(parent >= 0 && nested > parent && tools > nested, "candidate order is parent exe, win-x64, then C:\\Tools");
    }
}
