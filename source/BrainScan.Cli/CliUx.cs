using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using BrainScan.Core;

namespace BrainScan.Cli;

/// <summary>Plain-language usage decisions that stay testable without a console.</summary>
public static class CliUx
{
    public const string PressAnyKeyToClose = "Press any key to close...";

    public const string DoubleClickQuickstart = """
Brain Scan checks a GGUF model file before you load it.

Copy one of these into a terminal:

  brainscan C:\Models\Qwen3-8B-Q4_K_M.gguf
  brainscan C:\Models
  brainscan check --ollama qwen3.5:2b-q8_0

Run 'brainscan --help' for every option.
""";

    private static readonly HashSet<string> MistakenVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "scan", "verify", "test", "inspect", "analyze", "analyse", "audit", "run", "check-model",
    };

    // name:tag, or hf.co/org/repo:tag. Drive paths are rejected before this runs.
    private static readonly Regex ModelName = new(
        @"^(?:[A-Za-z0-9][A-Za-z0-9._+-]*|hf\.co(?:/[A-Za-z0-9][A-Za-z0-9._+-]*)+):[A-Za-z0-9][A-Za-z0-9._+-]*$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    /// True only for a Windows double-click: no arguments, this process owns the console
    /// (GetConsoleProcessList count is exactly 1), and stdin, stdout, and stderr are all live.
    /// A failed console count is passed as a value other than 1 and stays false.
    /// </summary>
    public static bool ShouldShowDoubleClickQuickstart(
        int argCount,
        bool isWindows,
        int consoleProcessCount,
        bool stdinRedirected,
        bool stdoutRedirected,
        bool stderrRedirected)
    {
        if (argCount != 0 || !isWindows || consoleProcessCount != 1) return false;
        return !stdinRedirected && !stdoutRedirected && !stderrRedirected;
    }

    public static bool IsMistakenVerb(string token) =>
        !string.IsNullOrEmpty(token) && MistakenVerbs.Contains(token);

    public static bool IsWindowsDrivePath(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length < 2) return false;
        if (!char.IsLetter(value[0]) || value[1] != ':') return false;
        return value.Length == 2 || value[2] is '\\' or '/';
    }

    public static bool LooksLikeOllamaModelName(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || IsWindowsDrivePath(token) || token.Contains('\\')) return false;
        return ModelName.IsMatch(token);
    }

    public static bool PathExists(string path)
    {
        try { return File.Exists(path) || Directory.Exists(path); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or PathTooLongException)
        { return false; }
    }

    /// <summary>Verb and model-name hints for a plain scan. Null means the paths should be scanned as usual.</summary>
    public static string? ScanPositionalProblem(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return null;
        if (IsMistakenVerb(paths[0]) && !PathExists(paths[0])) return MistakenVerbError(paths[0]);
        foreach (var path in paths)
            if (LooksLikeOllamaModelName(path) && !PathExists(path)) return OllamaModelNameError(path);
        return null;
    }

    /// <summary>Model-name hint for <c>brainscan check &lt;name:tag&gt;</c> when --ollama was not used.</summary>
    public static string? CheckPathProblem(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !LooksLikeOllamaModelName(path) || PathExists(path)) return null;
        return OllamaModelNameError(path);
    }

    public static string MistakenVerbError(string token)
    {
        var shown = TextSanitizer.Clean(token);
        return "error: '" + shown + "' is not a command. To scan a file or folder: brainscan <file-or-folder>\n"
            + "To run the full model check: brainscan check <file.gguf>   or   brainscan check --ollama <model>";
    }

    public static string OllamaModelNameError(string token)
    {
        var shown = TextSanitizer.Clean(token);
        return "error: '" + shown + "' looks like an Ollama model name, not a file. Add --ollama:\n"
            + "  brainscan check --ollama " + shown;
    }

    /// <summary>Count of processes attached to this console. 0 means the call failed or this is not Windows.</summary>
    internal static int WindowsConsoleProcessCount()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        try
        {
            var list = new uint[16];
            uint n = GetConsoleProcessList(list, (uint)list.Length);
            if (n == 0) return 0;
            if (n > list.Length)
            {
                list = new uint[n];
                n = GetConsoleProcessList(list, (uint)list.Length);
                if (n == 0 || n > list.Length) return 0;
            }
            return (int)n;
        }
        catch { return 0; }
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList(uint[] processIds, uint processCount);
}
