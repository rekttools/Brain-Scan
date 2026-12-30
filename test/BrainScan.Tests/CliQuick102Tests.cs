namespace BrainScan.Tests;

public static partial class Tests
{
    public static void Cli_QuickOptionExplainsRemoval()
    {
        var path = Write("removed-quick.gguf", Fixtures.Good().Build());
        var cases = new[]
        {
            new[] { path, "--quick", "--no-ledger" },
            new[] { "--quick", path },
            new[] { "check", path, "--quick", "--no-ledger" },
            new[] { "check", "--ollama", "example:latest", "--quick", "--no-ledger" },
        };
        foreach (var args in cases)
        {
            var (code, stdout, stderr) = Cli(args);
            Eq(3, code, string.Join(" ", args));
            Eq("", stdout, "rejected option prints no result");
            True(stderr.Contains("Quick mode (--quick) was removed in 1.0.1 because every scan is now full.", StringComparison.Ordinal), stderr);
            True(stderr.Contains("brainscan check <file>", StringComparison.Ordinal), stderr);
            True(stderr.Contains("normal scan with 'brainscan <file>'", StringComparison.Ordinal), stderr);
        }
        var (otherCode, _, otherErr) = Cli(path, "--not-an-option", "--no-ledger");
        Eq(3, otherCode, "other unknown option");
        True(otherErr.Contains("unknown option --not-an-option", StringComparison.Ordinal), otherErr);
    }
}
