using BrainScan.Cli;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    private sealed class L1Process : IProcessRunner
    {
        public string? VersionPath { get; init; }
        public string VersionText { get; init; } = "version: 9.9.9-test";
        public List<string> Calls { get; } = new();

        public ProcessResult Run(string fileName, string arguments, int timeoutMs, CancellationToken ct)
        {
            Calls.Add(fileName + " " + arguments);
            if (VersionPath is not null
                && string.Equals(fileName, VersionPath, StringComparison.OrdinalIgnoreCase)
                && arguments == "--version")
                return new ProcessResult { Ok = true, ExitCode = 0, Output = VersionText };
            return new ProcessResult { Error = "not found" };
        }
    }

    private static (int Code, string Out, string Err, List<string> Calls) L1Cli(L1Process process, params string[] args)
    {
        var clients = new CheckClients
        {
            Hub = new FakeHub(),
            Ollama = new FakeOllama(),
            Process = process,
            OllamaModelsDir = Dir("l1-ollama-unused"),
            NoLedger = true,
        };
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = CliApp.Run(args, stdout, stderr, CancellationToken.None, clients);
        return (code, stdout.ToString(), stderr.ToString(), process.Calls);
    }

    public static void L1_ExplicitMissingLlamaCppPathFails()
    {
        var model = SaveTiny("l1-missing-model");
        string missing = Path.Combine(Dir("l1-missing-llama"), "no-llama");
        True(!File.Exists(missing) && !Directory.Exists(missing), missing);
        var (code, stdout, stderr, calls) = L1Cli(new L1Process(), "check", model, "--no-ledger", "--llama-cpp", missing, "--details");
        Eq(3, code, stderr);
        True(stderr.Contains("error: The llama.cpp path could not be read: " + missing, StringComparison.Ordinal), stderr);
        True(!stderr.Contains("Exception", StringComparison.Ordinal), stderr);
        True(!stdout.Contains("Overall:", StringComparison.Ordinal), stdout);
        Eq(0, calls.Count, "missing path is rejected before a probe");
    }

    public static void L1_ExplicitDirectoryLlamaCppPathFails()
    {
        var model = SaveTiny("l1-dir-model");
        string directory = Dir("l1-llama-directory");
        True(Directory.Exists(directory), directory);
        var (code, stdout, stderr, _) = L1Cli(new L1Process(), "check", model, "--no-ledger", "--llama-cpp", directory, "--details");
        Eq(3, code, stderr);
        True(stderr.Contains("error: The llama.cpp path could not be read: " + directory, StringComparison.Ordinal), stderr);
        True(!stderr.Contains("Exception", StringComparison.Ordinal), stderr);
        True(!stdout.Contains("Overall:", StringComparison.Ordinal), stdout);
    }

    public static void L1_ExplicitValidLlamaCppPathReportsVersion()
    {
        var model = SaveTiny("l1-valid-model");
        string bin = Write("llama-explicit.bin", new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' }, Dir("l1-valid-llama"));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(bin, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var process = new L1Process { VersionPath = bin };
        var (code, stdout, stderr, calls) = L1Cli(process, "check", model, "--no-ledger", "--llama-cpp", bin, "--details");
        Eq(0, code, stdout + stderr);
        True(stdout.Contains("Overall: GOOD", StringComparison.Ordinal), stdout);
        True(stdout.Contains("llama.cpp version: 9.9.9-test.", StringComparison.Ordinal), stdout);
        True(!stderr.Contains("could not be read", StringComparison.Ordinal), stderr);
        True(calls.Contains(bin + " --version"), "probed the explicit path: " + string.Join(" | ", calls));
        True(!calls.Any(c => c.StartsWith("llama-server ", StringComparison.Ordinal) || c.StartsWith("llama-cli ", StringComparison.Ordinal)),
            "explicit path skips auto-discovery: " + string.Join(" | ", calls));
    }

    public static void L1_OmittedLlamaCppKeepsDiscovery()
    {
        var model = SaveTiny("l1-omitted-model");
        var (code, stdout, stderr, calls) = L1Cli(new L1Process(), "check", model, "--no-ledger", "--details");
        Eq(0, code, stdout + stderr);
        True(stdout.Contains("Overall: GOOD", StringComparison.Ordinal), stdout);
        True(stdout.Contains("No Ollama or llama.cpp was found on this machine. That does not change this result.", StringComparison.Ordinal), stdout);
        True(!stderr.Contains("could not be read", StringComparison.Ordinal), stderr);
        True(!stdout.Contains("could not be read", StringComparison.Ordinal), stdout);
        True(calls.Contains("llama-server --version"), string.Join(" | ", calls));
        True(calls.Contains("llama-cli --version"), string.Join(" | ", calls));
    }
}
