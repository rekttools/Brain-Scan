using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace BrainScan.Core;

/// <summary>One GET. Failures are returned, never thrown.</summary>
public interface IHubClient
{
    HubGet Get(string url, CancellationToken ct);
}

public sealed class HubGet
{
    public bool Ok { get; init; }
    public int Status { get; init; }
    public string? Body { get; init; }
    public string? Error { get; init; }
}

/// <summary>
/// Decides whether a hub redirect may be followed. Only HTTPS hosts on the Hugging Face allowlist,
/// never a downgrade, and never a loopback, private, or link-local target.
/// </summary>
internal static class HubRedirectPolicy
{
    public const int MaxHops = 5;

    private static readonly string[] SensitiveHeaders =
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Cookie2", "X-Api-Key", "X-Auth-Token",
    };

    internal static IReadOnlyList<string> SensitiveHeaderNames => SensitiveHeaders;

    internal static bool TryGetNext(Uri current, Uri? location, out Uri next, out string why)
    {
        next = current;
        why = "";
        if (location is null)
        {
            why = "The redirect had no Location header.";
            return false;
        }
        Uri resolved;
        try { resolved = location.IsAbsoluteUri ? location : new Uri(current, location); }
        catch (UriFormatException)
        {
            why = "The redirect Location was not a valid URL.";
            return false;
        }
        if (!string.IsNullOrEmpty(resolved.UserInfo))
        {
            why = "The redirect URL contains user info.";
            return false;
        }
        if (!resolved.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            why = current.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                ? "The redirect would downgrade HTTPS to " + resolved.Scheme + "."
                : "Brain Scan only follows redirects to HTTPS Hugging Face hosts.";
            return false;
        }
        if (IsBlockedAddress(resolved))
        {
            why = "The redirect target is a loopback, private, or link-local address.";
            return false;
        }
        if (!HostAllowed(resolved.IdnHost))
        {
            why = "The redirect host is not on the Hugging Face allowlist.";
            return false;
        }
        next = resolved;
        return true;
    }

    internal static bool HostAllowed(string host)
    {
        host = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0 || IPAddress.TryParse(host, out _)) return false;
        if (host.Equals("huggingface.co", StringComparison.Ordinal) || host.Equals("hf.co", StringComparison.Ordinal))
            return true;
        if (host.EndsWith(".huggingface.co", StringComparison.Ordinal) && host.Length > "huggingface.co".Length + 1)
            return true;
        if (host.EndsWith(".hf.co", StringComparison.Ordinal) && host.Length > "hf.co".Length + 1)
            return true;
        return false;
    }

    private static bool IsBlockedAddress(Uri uri)
    {
        var host = uri.IdnHost.Trim().TrimEnd('.');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.IsLoopback) return true;
        if (!IPAddress.TryParse(host, out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            if (bytes[0] is 0 or 10 or 127) return true;
            if (bytes[0] == 169 && bytes[1] == 254) return true;
            if (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) return true;
            if (bytes[0] == 192 && bytes[1] == 168) return true;
            if (bytes[0] == 100 && bytes[1] is >= 64 and <= 127) return true;
            if (bytes[0] >= 224) return true;
        }
        else if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            if ((bytes[0] & 0xFE) == 0xFC) return true; // fc00::/7 unique local
            if (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80) return true; // fe80::/10 link-local
            if (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0xC0) return true; // fec0::/10 site-local
            if (bytes[0] == 0xFF) return true; // multicast
        }
        return false;
    }
}

/// <summary>GETs public hub files. Timeout defaults to 10 seconds. Sends no model, hash, or path.</summary>
public sealed class HttpHubClient : IHubClient, IDisposable
{
    public const int MaxResponseBytes = 10 * 1024 * 1024; // 10,485,760 bytes
    internal const string UserAgent = "brainscan/1.0.2";
    private readonly HttpClient _http;
    private readonly int _maxBytes;

    public HttpHubClient(int timeoutSeconds = 10, int maxResponseBytes = MaxResponseBytes)
        : this(CreateHandler(), timeoutSeconds, maxResponseBytes) { }

    internal HttpHubClient(HttpMessageHandler handler, int timeoutSeconds = 10, int maxResponseBytes = MaxResponseBytes)
    {
        _maxBytes = Math.Max(1024, maxResponseBytes);
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 120)) };
    }

    internal void SetDefaultHeaderForTests(string name, string value) =>
        _http.DefaultRequestHeaders.TryAddWithoutValidation(name, value);

    private static HttpMessageHandler CreateHandler() => new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
    };

    public static void ValidateHubUrl(string? hubUrl)
    {
        if (string.IsNullOrWhiteSpace(hubUrl))
            throw new ArgumentException("The --hub-url cannot be empty.");
        if (!Uri.TryCreate(hubUrl.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
            throw new ArgumentException("The --hub-url is not a valid URL.");
        if (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return;
        if (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && OllamaHosts.IsLoopback(uri)) return;
        throw new ArgumentException("The --hub-url must use https:// (plain http:// is allowed only for localhost).");
    }

    public HubGet Get(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var current))
            return new HubGet { Error = "The request URL is not valid." };
        Uri? previous = null;
        try
        {
            for (int hop = 0; ; hop++)
            {
                bool hostChanged = previous is not null
                    && !string.Equals(previous.IdnHost, current.IdnHost, StringComparison.OrdinalIgnoreCase);
                if (hostChanged) StripSensitiveHeaders();
                using var req = new HttpRequestMessage(HttpMethod.Get, current);
                req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                using var resp = _http.Send(req, HttpCompletionOption.ResponseHeadersRead, ct);
                int code = (int)resp.StatusCode;
                if (code is 301 or 302 or 303 or 307 or 308)
                {
                    if (hop >= HubRedirectPolicy.MaxHops)
                        return new HubGet { Status = code, Error = RedirectError(code, "Too many redirects.") };
                    if (!HubRedirectPolicy.TryGetNext(current, resp.Headers.Location, out var next, out var why))
                        return new HubGet { Status = code, Error = RedirectError(code, why) };
                    previous = current;
                    current = next;
                    continue;
                }
                return ReadBody(resp, code, ct);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
        {
            return new HubGet { Error = "Couldn't reach the server." };
        }
    }

    private void StripSensitiveHeaders()
    {
        foreach (var name in HubRedirectPolicy.SensitiveHeaderNames)
            _http.DefaultRequestHeaders.Remove(name);
    }

    private static string RedirectError(int code, string why)
    {
        var extra = string.IsNullOrWhiteSpace(why) ? "" : " " + why.Trim();
        return "The server returned a redirect (" + code + "), which Brain Scan does not follow." + extra;
    }

    private HubGet ReadBody(HttpResponseMessage resp, int code, CancellationToken ct)
    {
        if (resp.Content is null)
        {
            if (resp.IsSuccessStatusCode) return new HubGet { Ok = true, Status = code, Body = "" };
            return new HubGet { Status = code, Error = "The server returned " + code + "." };
        }
        if (resp.Content.Headers.ContentLength is long declared && declared > _maxBytes)
            return new HubGet { Status = code, Error = "The server response was too large." };
        using var stream = resp.Content.ReadAsStream(ct);
        using var ms = new MemoryStream();
        var buf = new byte[16384];
        int total = 0;
        while (true)
        {
            int n = stream.Read(buf, 0, buf.Length);
            if (n <= 0) break;
            total += n;
            if (total > _maxBytes)
                return new HubGet { Status = code, Error = "The server response was too large." };
            ms.Write(buf, 0, n);
        }
        var body = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        if (!resp.IsSuccessStatusCode)
            return new HubGet { Status = code, Body = body, Error = "The server returned " + code + "." };
        return new HubGet { Ok = true, Status = code, Body = body };
    }

    public void Dispose() => _http.Dispose();
}

public interface IOllamaClient
{
    string Host { get; }
    /// <summary>Set when the host is not on this machine.</summary>
    string? Notice { get; }
    OllamaVersionResult GetVersion(CancellationToken ct);
    OllamaPsResult GetRunning(CancellationToken ct);
    OllamaGenerateResult Generate(OllamaGenerateRequest request, CancellationToken ct);
}

public sealed class OllamaVersionResult
{
    public bool Ok { get; init; }
    public string? Version { get; init; }
    public string? Error { get; init; }
}

public sealed class OllamaPsResult
{
    public bool Ok { get; init; }
    public List<string> Models { get; init; } = new();
    public string? Error { get; init; }
}

public sealed class OllamaGenerateRequest
{
    public required string Model { get; init; }
    public required string Prompt { get; init; }
    public int NumCtx { get; init; } = 32768;
    public int NumPredict { get; init; } = 200;
    public int Seed { get; init; }
    public double Temperature { get; init; }
    public bool ThinkFalse { get; init; } = true;
    /// <summary>When true, the body includes keep_alive 0 so only a load we started is unloaded.</summary>
    public bool KeepAliveZero { get; init; }
}

public sealed class OllamaGenerateResult
{
    public bool Ok { get; init; }
    public string Response { get; init; } = "";
    public string? DoneReason { get; init; }
    public string? Error { get; init; }
}

/// <summary>Loopback unless an explicit host is passed. Only /api/version, /api/ps and /api/generate.</summary>
public static class OllamaHosts
{
    public static Uri Resolve(string? explicitHost, out string? notice)
    {
        notice = null;
        if (!string.IsNullOrWhiteSpace(explicitHost))
        {
            var u = Parse(explicitHost);
            if (!IsLoopback(u))
                notice = "This Ollama host is not on this machine. Prompts and answers are sent there, and only there.";
            return u;
        }
        var env = Environment.GetEnvironmentVariable("OLLAMA_HOST");
        if (!string.IsNullOrWhiteSpace(env))
        {
            try
            {
                var u = Parse(env);
                if (IsLoopback(u)) return u;
            }
            catch (ArgumentException) { }
        }
        return new Uri("http://127.0.0.1:11434");
    }

    public static bool IsLoopback(Uri u)
    {
        if (u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip)) return IPAddress.IsLoopback(ip);
        return false;
    }

    public static Uri Parse(string text)
    {
        var s = text.Trim();
        if (!s.Contains("://", StringComparison.Ordinal)) s = "http://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || string.IsNullOrEmpty(u.Host))
            throw new ArgumentException("The Ollama host is not a valid address.");
        return u;
    }
}

public sealed class HttpOllamaClient : IOllamaClient, IDisposable
{
    internal const string TimeoutMessage = "Ollama timed out waiting for the model to load or reply.";
    internal const string UnreachableMessage = "Couldn't reach Ollama on this machine.";

    private readonly HttpClient _http;
    private readonly int _timeoutSeconds;
    private readonly int? _generateTimeoutSeconds;
    public string Host { get; }
    public string? Notice { get; }

    public HttpOllamaClient(string? explicitHost, int timeoutSeconds = 10)
        : this(explicitHost, timeoutSeconds, generateTimeoutSeconds: null) { }

    /// <summary>
    /// Tests pass generateTimeoutSeconds so a delayed /api/generate can be classified without waiting out the 300 s cold-load window.
    /// Production calls leave it null and use <see cref="GenerateRequestTimeoutSeconds"/>.
    /// </summary>
    internal HttpOllamaClient(string? explicitHost, int timeoutSeconds, int? generateTimeoutSeconds)
    {
        var uri = OllamaHosts.Resolve(explicitHost, out var notice);
        Notice = notice;
        Host = uri.GetLeftPart(UriPartial.Authority);
        _timeoutSeconds = timeoutSeconds;
        _generateTimeoutSeconds = generateTimeoutSeconds is int over ? Math.Clamp(over, 1, 600) : null;
        _http = new HttpClient { BaseAddress = uri, Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>/api/version and /api/ps. Default 10 s, clamped to 5–30 s.</summary>
    internal static int ShortRequestTimeoutSeconds(int timeoutSeconds) => Math.Clamp(timeoutSeconds, 5, 30);

    /// <summary>/api/generate. At least 300 s so a cold load can finish, and at most 600 s.</summary>
    internal static int GenerateRequestTimeoutSeconds(int timeoutSeconds) =>
        Math.Clamp(Math.Max(timeoutSeconds, 300), 15, 600);

    internal static int RequestTimeoutSeconds(string path, int timeoutSeconds, int? generateTimeoutSeconds = null)
    {
        if (!string.Equals(path, "/api/generate", StringComparison.Ordinal))
            return ShortRequestTimeoutSeconds(timeoutSeconds);
        if (generateTimeoutSeconds is int over)
            return Math.Clamp(over, 1, 600);
        return GenerateRequestTimeoutSeconds(timeoutSeconds);
    }

    /// <summary>
    /// Maps a transport failure to a user-facing error. Returns null when the caller cancelled
    /// (the caller must rethrow) or when the exception is not a timeout or a connection failure.
    /// </summary>
    internal static string? TransportError(Exception ex, CancellationToken caller, bool timeoutFired)
    {
        if (caller.IsCancellationRequested) return null;
        if (HasTimeout(ex) || (ex is OperationCanceledException && timeoutFired))
            return TimeoutMessage;
        if (ex is HttpRequestException or IOException or InvalidOperationException)
            return UnreachableMessage;
        return null;
    }

    private static bool HasTimeout(Exception ex)
    {
        for (Exception? cur = ex; cur is not null; cur = cur.InnerException)
            if (cur is TimeoutException) return true;
        return false;
    }

    public OllamaVersionResult GetVersion(CancellationToken ct)
    {
        var (ok, status, body, err) = Send(HttpMethod.Get, "/api/version", null, ct);
        if (!ok) return new OllamaVersionResult { Error = err ?? "Couldn't reach Ollama." };
        try
        {
            using var doc = JsonDocument.Parse(body ?? "");
            var version = doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
            return new OllamaVersionResult { Ok = !string.IsNullOrWhiteSpace(version), Version = version, Error = version is null ? "Ollama sent no version." : null };
        }
        catch (JsonException) { return new OllamaVersionResult { Error = "Ollama sent a version Brain Scan could not read." }; }
    }

    public OllamaPsResult GetRunning(CancellationToken ct)
    {
        var (ok, _, body, err) = Send(HttpMethod.Get, "/api/ps", null, ct);
        if (!ok) return new OllamaPsResult { Error = err ?? "Couldn't reach Ollama." };
        try
        {
            var names = new List<string>();
            using var doc = JsonDocument.Parse(body ?? "");
            if (doc.RootElement.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in models.EnumerateArray())
                {
                    string? name = null;
                    if (m.TryGetProperty("name", out var n)) name = n.GetString();
                    else if (m.TryGetProperty("model", out var n2)) name = n2.GetString();
                    if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
                }
            }
            return new OllamaPsResult { Ok = true, Models = names };
        }
        catch (JsonException) { return new OllamaPsResult { Error = "Ollama sent a process list Brain Scan could not read." }; }
    }

    public OllamaGenerateResult Generate(OllamaGenerateRequest request, CancellationToken ct)
    {
        var body = WriteGenerate(request, think: request.ThinkFalse);
        var (ok, status, text, err) = Send(HttpMethod.Post, "/api/generate", body, ct);
        if (!ok && request.ThinkFalse && status == 400 && (text?.Contains("think", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            body = WriteGenerate(request, think: false);
            (ok, status, text, err) = Send(HttpMethod.Post, "/api/generate", body, ct);
        }
        if (!ok) return new OllamaGenerateResult { Error = PlainError(text, err) };
        try
        {
            using var doc = JsonDocument.Parse(text!);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
                return new OllamaGenerateResult { Error = e.GetString() };
            var response = root.TryGetProperty("response", out var r) ? r.GetString() ?? "" : "";
            var done = root.TryGetProperty("done_reason", out var d) ? d.GetString() : null;
            return new OllamaGenerateResult { Ok = true, Response = response, DoneReason = done };
        }
        catch (JsonException) { return new OllamaGenerateResult { Error = "Ollama sent an answer Brain Scan could not read." }; }
    }

    private (bool Ok, int Status, string? Body, string? Error) Send(HttpMethod method, string path, byte[]? body, CancellationToken ct)
    {
        // Ctrl-C cancels the caller's token. That must stay a cancellation, not an error string.
        ct.ThrowIfCancellationRequested();
        int seconds = RequestTimeoutSeconds(path, _timeoutSeconds, _generateTimeoutSeconds);
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        try
        {
            using var req = new HttpRequestMessage(method, path);
            if (body is not null) req.Content = new ByteArrayContent(body) { Headers = { { "Content-Type", "application/json" } } };
            using var resp = _http.Send(req, linked.Token);
            using var stream = resp.Content.ReadAsStream(linked.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = reader.ReadToEnd();
            if (!resp.IsSuccessStatusCode)
                return (false, (int)resp.StatusCode, text, "Ollama returned " + (int)resp.StatusCode + ".");
            return (true, (int)resp.StatusCode, text, null);
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested)
            {
                if (ex is OperationCanceledException) throw;
                throw new OperationCanceledException(ct);
            }
            // TaskCanceledException derives from OperationCanceledException. The caller's token,
            // the timeout token, and an inner TimeoutException tell a cold-load timeout from Ctrl-C.
            var mapped = TransportError(ex, ct, timeoutCts.IsCancellationRequested);
            if (mapped is not null)
                return (false, 0, null, mapped);
            throw;
        }
    }

    private static byte[] WriteGenerate(OllamaGenerateRequest request, bool think)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("model", request.Model);
            w.WriteString("prompt", request.Prompt);
            w.WriteBoolean("stream", false);
            if (think) w.WriteBoolean("think", false);
            if (request.KeepAliveZero) w.WriteNumber("keep_alive", 0);
            w.WriteStartObject("options");
            w.WriteNumber("temperature", request.Temperature);
            w.WriteNumber("seed", request.Seed);
            w.WriteNumber("num_ctx", request.NumCtx);
            w.WriteNumber("num_predict", request.NumPredict);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    private static string PlainError(string? body, string? fallback)
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
                    return e.GetString() ?? fallback ?? "Ollama refused the request.";
            }
            catch (JsonException) { }
        }
        return fallback ?? "Ollama refused the request.";
    }

    public void Dispose() => _http.Dispose();
}

public interface IProcessRunner
{
    ProcessResult Run(string fileName, string arguments, int timeoutMs, CancellationToken ct);
}

public sealed class ProcessResult
{
    public bool Ok { get; init; }
    public bool TimedOut { get; init; }
    public int ExitCode { get; init; }
    public string Output { get; init; } = "";
    public string? Error { get; init; }
}

/// <summary>Runs a version probe. Failures are returned, never thrown. Timeout is the caller's.</summary>
public sealed class ProcessRunner : IProcessRunner
{
    public ProcessResult Run(string fileName, string arguments, int timeoutMs, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = new Process { StartInfo = psi };
            if (!p.Start()) return new ProcessResult { Error = "not found" };
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            var deadline = Environment.TickCount64 + Math.Max(1, timeoutMs);
            while (!p.WaitForExit(100))
            {
                if (ct.IsCancellationRequested || Environment.TickCount64 >= deadline)
                {
                    try { p.Kill(entireProcessTree: true); } catch (Exception) { }
                    try { p.WaitForExit(5000); } catch (Exception) { }
                    ct.ThrowIfCancellationRequested();
                    return new ProcessResult { TimedOut = true, Error = fileName + " did not finish in time." };
                }
            }
            p.WaitForExit();
            string text;
            try { text = (outTask.GetAwaiter().GetResult() + "\n" + errTask.GetAwaiter().GetResult()).Trim(); }
            catch (Exception) { text = ""; }
            return new ProcessResult { Ok = p.ExitCode == 0, ExitCode = p.ExitCode, Output = text };
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return new ProcessResult { Error = "not found" };
        }
    }
}
