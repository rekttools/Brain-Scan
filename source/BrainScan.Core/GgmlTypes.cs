namespace BrainScan.Core;

/// <summary>How deeply the scanner can look inside a tensor type.</summary>
public enum CheckDepth
{
    /// <summary>Every value is decoded and checked.</summary>
    Values,
    /// <summary>Only the per-block scale numbers are checked (NaN/Inf, extreme scales, zero blocks).</summary>
    ScalesOnly,
    /// <summary>Layout and size are checked, values are not.</summary>
    NotChecked,
}

/// <summary>Static facts about one ggml tensor type.</summary>
public sealed record GgmlTypeInfo(int Id, string Name, int BlockSize, int TypeSize, CheckDepth Depth, int ScaleOffset = -1);

/// <summary>ggml tensor type table (ids follow ggml.h).</summary>
public static class GgmlTypes
{
    public const int F32 = 0, F16 = 1, Q4_0 = 2, Q4_1 = 3, Q5_0 = 6, Q5_1 = 7, Q8_0 = 8, Q8_1 = 9,
        Q2_K = 10, Q3_K = 11, Q4_K = 12, Q5_K = 13, Q6_K = 14, Q8_K = 15,
        IQ2_XXS = 16, IQ2_XS = 17, IQ3_XXS = 18, IQ1_S = 19, IQ4_NL = 20, IQ3_S = 21, IQ2_S = 22, IQ4_XS = 23,
        I8 = 24, I16 = 25, I32 = 26, I64 = 27, F64 = 28, IQ1_M = 29, BF16 = 30, TQ1_0 = 34, TQ2_0 = 35, MXFP4 = 39, NVFP4 = 40, Q1_0 = 41, Q2_0 = 42, F8_E4M3 = 43;

    private static readonly Dictionary<int, GgmlTypeInfo> Table = new()
    {
        [F32] = new(F32, "F32", 1, 4, CheckDepth.Values),
        [F16] = new(F16, "F16", 1, 2, CheckDepth.Values),
        [BF16] = new(BF16, "BF16", 1, 2, CheckDepth.Values),
        [F64] = new(F64, "F64", 1, 8, CheckDepth.Values),
        [Q4_0] = new(Q4_0, "Q4_0", 32, 18, CheckDepth.Values),
        [Q4_1] = new(Q4_1, "Q4_1", 32, 20, CheckDepth.Values),
        [Q5_0] = new(Q5_0, "Q5_0", 32, 22, CheckDepth.Values),
        [Q5_1] = new(Q5_1, "Q5_1", 32, 24, CheckDepth.Values),
        [Q8_0] = new(Q8_0, "Q8_0", 32, 34, CheckDepth.Values),
        [Q8_1] = new(Q8_1, "Q8_1", 32, 36, CheckDepth.ScalesOnly, 0),
        [Q2_K] = new(Q2_K, "Q2_K", 256, 84, CheckDepth.Values),
        [Q3_K] = new(Q3_K, "Q3_K", 256, 110, CheckDepth.Values),
        [Q4_K] = new(Q4_K, "Q4_K", 256, 144, CheckDepth.Values),
        [Q5_K] = new(Q5_K, "Q5_K", 256, 176, CheckDepth.Values),
        [Q6_K] = new(Q6_K, "Q6_K", 256, 210, CheckDepth.Values),
        [Q8_K] = new(Q8_K, "Q8_K", 256, 292, CheckDepth.NotChecked),
        [IQ2_XXS] = new(IQ2_XXS, "IQ2_XXS", 256, 66, CheckDepth.ScalesOnly, 0),
        [IQ2_XS] = new(IQ2_XS, "IQ2_XS", 256, 74, CheckDepth.ScalesOnly, 0),
        [IQ3_XXS] = new(IQ3_XXS, "IQ3_XXS", 256, 98, CheckDepth.ScalesOnly, 0),
        [IQ1_S] = new(IQ1_S, "IQ1_S", 256, 50, CheckDepth.ScalesOnly, 0),
        [IQ4_NL] = new(IQ4_NL, "IQ4_NL", 32, 18, CheckDepth.Values),
        [IQ3_S] = new(IQ3_S, "IQ3_S", 256, 110, CheckDepth.ScalesOnly, 0),
        [IQ2_S] = new(IQ2_S, "IQ2_S", 256, 82, CheckDepth.ScalesOnly, 0),
        [IQ4_XS] = new(IQ4_XS, "IQ4_XS", 256, 136, CheckDepth.Values),
        [I8] = new(I8, "I8", 1, 1, CheckDepth.NotChecked),
        [I16] = new(I16, "I16", 1, 2, CheckDepth.NotChecked),
        [I32] = new(I32, "I32", 1, 4, CheckDepth.NotChecked),
        [I64] = new(I64, "I64", 1, 8, CheckDepth.NotChecked),
        [IQ1_M] = new(IQ1_M, "IQ1_M", 256, 56, CheckDepth.NotChecked),
        [TQ1_0] = new(TQ1_0, "TQ1_0", 256, 54, CheckDepth.ScalesOnly, 52),
        [TQ2_0] = new(TQ2_0, "TQ2_0", 256, 66, CheckDepth.ScalesOnly, 64),
        [MXFP4] = new(MXFP4, "MXFP4", 32, 17, CheckDepth.NotChecked),
        // NVFP4: upstream ggml.h GGML_TYPE_NVFP4 = 40, QK_NVFP4 = 64, block = 4 UE4M3 scales + 32 bytes of E2M1 = 36.
        [NVFP4] = new(NVFP4, "NVFP4", 64, 36, CheckDepth.NotChecked),
        // Q1_0 (QK1_0 = 128, fp16 scale + 16 bytes), Q2_0 (QK2_0 = 64, fp16 scale + 16 bytes) and F8_E4M3 (1 byte) are
        // also in upstream ggml.h / ggml-common.h. Newer than this tool's decoders: sized and laid out, values not checked.
        [Q1_0] = new(Q1_0, "Q1_0", 128, 18, CheckDepth.NotChecked),
        [Q2_0] = new(Q2_0, "Q2_0", 64, 18, CheckDepth.NotChecked),
        [F8_E4M3] = new(F8_E4M3, "F8_E4M3", 1, 1, CheckDepth.NotChecked),
    };

    public static GgmlTypeInfo? Get(int id) => Table.TryGetValue(id, out var t) ? t : null;

    public static string NameOf(int id) => Get(id)?.Name ?? $"type {id}";

    public static IEnumerable<GgmlTypeInfo> All => Table.Values.OrderBy(t => t.Id);
}
