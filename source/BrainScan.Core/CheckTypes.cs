namespace BrainScan.Core;

public enum CheckStatus { Good, Warning, Bad, NotChecked }

/// <summary>One of the nine model checks. NotChecked never changes the exit code.</summary>
public sealed class CheckResult
{
    public int Number { get; set; }
    public required string Id { get; set; }
    public required string Title { get; set; }
    public CheckStatus Status { get; set; }
    public string Reason { get; set; } = "";
    public string WhatToDo { get; set; } = "";
    public List<string> Details { get; set; } = new();
    public Dictionary<string, string> Data { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>A chat template that was found, with the place it came from.</summary>
public sealed class TemplateText
{
    public required string Source { get; init; }
    public required string Text { get; init; }
    public required string Sha256 { get; init; }
}

/// <summary>Health scan plus the nine checks. Overall ignores NotChecked.</summary>
public sealed class ModelCheckReport
{
    public required ModelReport Health { get; init; }
    public List<CheckResult> Checks { get; } = new();
    public List<TemplateText> Templates { get; } = new();
    /// <summary>Set when --ollama-host points off this machine. The CLI prints it once.</summary>
    public string? Notice { get; set; }

    public CheckStatus Overall
    {
        get
        {
            var worst = Health.Verdict switch
            {
                Verdict.Warning => CheckStatus.Warning,
                Verdict.Bad => CheckStatus.Bad,
                _ => CheckStatus.Good,
            };
            foreach (var c in Checks)
            {
                if (c.Status == CheckStatus.NotChecked) continue;
                if (Rank(c.Status) > Rank(worst)) worst = c.Status;
            }
            return worst;
        }
    }

    public static int Rank(CheckStatus s) => s switch
    {
        CheckStatus.Bad => 3,
        CheckStatus.Warning => 2,
        CheckStatus.Good => 1,
        _ => 0,
    };

    public int ProblemCount
    {
        get
        {
            int n = Health.Verdict == Verdict.Good ? 0 : 1;
            foreach (var c in Checks)
                if (c.Status is CheckStatus.Warning or CheckStatus.Bad) n++;
            return n;
        }
    }
}

/// <summary>Settings for <see cref="ModelChecker.Run"/>. Network and process calls go through the interfaces.</summary>
public sealed class CheckOptions
{
    /// <summary>A separate copy for one model in a folder check, so one model's run can never affect the next.</summary>
    public CheckOptions Clone() => (CheckOptions)MemberwiseClone();

    public ScanOptions Scan { get; set; } = new();
    public bool Online { get; set; }
    /// <summary>Hub origin for --online. Default https://huggingface.co. Tests and mirrors pass their own.</summary>
    public string HubUrl { get; set; } = "https://huggingface.co";
    public string? Base { get; set; }
    public string? SourceRepo { get; set; }
    public string? ReferencePath { get; set; }
    public string? ReferenceGgufPath { get; set; }
    public string? MmprojPath { get; set; }
    public string? LlamaCppPath { get; set; }
    public string? OllamaName { get; set; }
    public string? OllamaModel { get; set; }
    public string? OllamaHost { get; set; }
    /// <summary>Override the Ollama models directory. When null, the usual per-system location is used.</summary>
    public string? OllamaModelsDir { get; set; }
    /// <summary>Empty means off. "quick" or "full" runs the prompt checks.</summary>
    public string PromptTests { get; set; } = "";
    public string? TriggersPath { get; set; }
    public int NumCtx { get; set; } = 32768;
    public bool LoadTest { get; set; }
    public string? LedgerPath { get; set; }
    public bool NoLedger { get; set; }
    public bool ShowTemplate { get; set; }
    public int HttpTimeoutSeconds { get; set; } = 10;
    public IHubClient? Hub { get; set; }
    public IOllamaClient? Ollama { get; set; }
    public IProcessRunner? Process { get; set; }

    public bool PromptTestsOn => PromptTests is "quick" or "full";
}
