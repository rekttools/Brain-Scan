using System.Text.Json;

namespace BrainScan.Tests;

public static partial class Tests
{
    public static void Cli_PlainScanAcceptsNoLedger()
    {
        var path = Write("plain-no-ledger.gguf", Fixtures.Good().Build());
        var (baseCode, baseOut, baseErr) = Cli(path, "--json", "--tensors", "--no-ledger");
        True(baseCode == 0 || baseCode == 1 || baseCode == 2, "plain scan exit " + baseCode + ": " + baseErr);
        using var doc = JsonDocument.Parse(baseOut);
        Eq("full", doc.RootElement.GetProperty("models")[0].GetProperty("mode").GetString(), "full scan");

        var (beforeCode, beforeOut, beforeErr) = Cli("--no-ledger", path, "--sha256", "--json");
        Eq(baseCode, beforeCode, "--no-ledger before the file: " + beforeErr);
        True(!beforeErr.Contains("unknown option", StringComparison.Ordinal), beforeErr);
        using var beforeDoc = JsonDocument.Parse(beforeOut);

        var (helpCode, help, _) = Cli("--help");
        Eq(0, helpCode, "help");
        var normalized = help.Replace("\r\n", "\n");
        int start = normalized.IndexOf("\nScan:\n", StringComparison.Ordinal);
        int end = normalized.IndexOf("\nIntegrity:\n", StringComparison.Ordinal);
        True(start >= 0 && end > start, "Scan section in help");
        True(normalized[start..end].Contains("  --no-ledger          Do not read or write the fingerprint ledger.", StringComparison.Ordinal), "--no-ledger listed under Scan");
    }
}
