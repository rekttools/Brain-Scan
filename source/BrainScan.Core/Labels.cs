using System.Text.RegularExpressions;

namespace BrainScan.Core;

/// <summary>Quant labels: general.file_type ids, file-name labels and the tensor type each label is built on.</summary>
public static class Labels
{
    // llama.cpp llama_ftype values.
    private static readonly Dictionary<int, string> FileTypes = new()
    {
        [0] = "F32", [1] = "F16", [2] = "Q4_0", [3] = "Q4_1", [7] = "Q8_0", [8] = "Q5_0", [9] = "Q5_1",
        [10] = "Q2_K", [11] = "Q3_K_S", [12] = "Q3_K_M", [13] = "Q3_K_L", [14] = "Q4_K_S", [15] = "Q4_K_M",
        [16] = "Q5_K_S", [17] = "Q5_K_M", [18] = "Q6_K", [19] = "IQ2_XXS", [20] = "IQ2_XS", [21] = "Q2_K_S",
        [22] = "IQ3_XS", [23] = "IQ3_XXS", [24] = "IQ1_S", [25] = "IQ4_NL", [26] = "IQ3_S", [27] = "IQ3_M",
        [28] = "IQ2_S", [29] = "IQ2_M", [30] = "IQ4_XS", [31] = "IQ1_M", [32] = "BF16", [36] = "TQ1_0",
        [37] = "TQ2_0", [38] = "MXFP4_MOE",
    };

    // The main tensor type a label is built on.
    private static readonly Dictionary<string, int[]> Primary = new(StringComparer.OrdinalIgnoreCase)
    {
        ["F32"] = new[] { GgmlTypes.F32 }, ["F16"] = new[] { GgmlTypes.F16 }, ["BF16"] = new[] { GgmlTypes.BF16 },
        ["Q4_0"] = new[] { GgmlTypes.Q4_0 }, ["Q4_1"] = new[] { GgmlTypes.Q4_1 }, ["Q5_0"] = new[] { GgmlTypes.Q5_0 },
        ["Q5_1"] = new[] { GgmlTypes.Q5_1 }, ["Q8_0"] = new[] { GgmlTypes.Q8_0 },
        ["Q2_K"] = new[] { GgmlTypes.Q2_K }, ["Q3_K"] = new[] { GgmlTypes.Q3_K }, ["Q4_K"] = new[] { GgmlTypes.Q4_K }, ["Q5_K"] = new[] { GgmlTypes.Q5_K }, ["Q2_K_S"] = new[] { GgmlTypes.Q2_K },
        ["Q3_K_S"] = new[] { GgmlTypes.Q3_K }, ["Q3_K_M"] = new[] { GgmlTypes.Q3_K }, ["Q3_K_L"] = new[] { GgmlTypes.Q3_K },
        ["Q4_K_S"] = new[] { GgmlTypes.Q4_K }, ["Q4_K_M"] = new[] { GgmlTypes.Q4_K },
        ["Q5_K_S"] = new[] { GgmlTypes.Q5_K }, ["Q5_K_M"] = new[] { GgmlTypes.Q5_K }, ["Q6_K"] = new[] { GgmlTypes.Q6_K },
        ["IQ2_XXS"] = new[] { GgmlTypes.IQ2_XXS }, ["IQ2_XS"] = new[] { GgmlTypes.IQ2_XS },
        ["IQ2_S"] = new[] { GgmlTypes.IQ2_S, GgmlTypes.IQ2_XS }, ["IQ2_M"] = new[] { GgmlTypes.IQ2_S },
        ["IQ3_XXS"] = new[] { GgmlTypes.IQ3_XXS }, ["IQ3_XS"] = new[] { GgmlTypes.IQ3_XXS, GgmlTypes.IQ3_S },
        ["IQ3_S"] = new[] { GgmlTypes.IQ3_S }, ["IQ3_M"] = new[] { GgmlTypes.IQ3_S },
        ["IQ1_S"] = new[] { GgmlTypes.IQ1_S }, ["IQ1_M"] = new[] { GgmlTypes.IQ1_M },
        ["IQ4_NL"] = new[] { GgmlTypes.IQ4_NL }, ["IQ4_XS"] = new[] { GgmlTypes.IQ4_XS },
        ["TQ1_0"] = new[] { GgmlTypes.TQ1_0 }, ["TQ2_0"] = new[] { GgmlTypes.TQ2_0 },
        ["MXFP4_MOE"] = new[] { GgmlTypes.MXFP4 },
    };

    // Longest names first so Q4_K_M wins over Q4_K.
    private static readonly Regex NameLabel = new(
        @"(?<![A-Za-z0-9])(IQ[1-4]_(?:XXS|XS|NL|S|M)|Q[2-6]_K_[SML]|Q2_K_S|Q[2-6]_K|Q[4-8]_[01]|BF16|F16|F32|MXFP4_MOE|TQ[12]_0)(?![A-Za-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string? FromFileType(int id) => FileTypes.TryGetValue(id, out var s) ? s : null;

    /// <summary>The quant label in a file name such as "model-Q4_K_M.gguf", or null.</summary>
    public static string? FromFileName(string fileName)
    {
        var m = NameLabel.Match(fileName);
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    public static int[]? PrimaryTypes(string label) => Primary.TryGetValue(label, out var t) ? t : null;

    /// <summary>
    /// Quant family used when comparing a label with what is inside: "Q3_K" and "IQ3_XXS" are both the
    /// 3-bit family and "Q2_K" and "IQ2_XS" both the 2-bit family. Other labels are their own family.
    /// Uploaders and Ollama often label an IQ3 mix as Q3_K_S, so these are treated as a match.
    /// </summary>
    public static string Family(string typeOrLabel)
    {
        var s = typeOrLabel.ToUpperInvariant();
        if (s.StartsWith("IQ2_") || s.StartsWith("Q2_K")) return "2BIT";
        if (s.StartsWith("IQ3_") || s.StartsWith("Q3_K")) return "3BIT";
        return s;
    }

    public static bool SameFamily(string a, string b) => Family(a) == Family(b);
}
