using BrainScan.Core;

namespace BrainScan.Tests;

/// <summary>Named synthetic fixtures shared by the tests and the --write-fixtures command.</summary>
public static class Fixtures
{
    public const int Rows = 64, Cols = 256; // 16,384 weights per matrix

    public static GgufWriter Base(string fileTypeLabel = "Q8_0", uint fileType = 7)
    {
        var w = new GgufWriter();
        w.Str("general.architecture", "llama").Str("general.name", "synthetic-test").U32("general.file_type", fileType);
        w.StrArray("tokenizer.ggml.tokens", new[] { "<s>", "</s>", "a", "b" });
        return w;
    }

    static ulong[] M => new ulong[] { Cols, Rows };

    /// <summary>A healthy mixed-type model: F32 norm, F16, BF16, Q8_0 and Q4_0 matrices.</summary>
    public static GgufWriter Good()
    {
        var w = Base();
        w.Add("token_embd.weight", GgmlTypes.Q8_0, M, GgufWriter.Q8_0(GgufWriter.Weights(Rows * Cols, 1)));
        w.Add("blk.0.attn_norm.weight", GgmlTypes.F32, new ulong[] { Cols }, GgufWriter.F32(Enumerable.Repeat(1.0f, Cols).ToArray()));
        w.Add("blk.0.attn_q.weight", GgmlTypes.Q8_0, M, GgufWriter.Q8_0(GgufWriter.Weights(Rows * Cols, 2)));
        w.Add("blk.0.attn_k.weight", GgmlTypes.Q8_0, M, GgufWriter.Q8_0(GgufWriter.Weights(Rows * Cols, 3)));
        w.Add("blk.0.ffn_up.weight", GgmlTypes.F16, M, GgufWriter.F16(GgufWriter.Weights(Rows * Cols, 4)));
        w.Add("blk.0.ffn_gate.weight", GgmlTypes.BF16, M, GgufWriter.BF16(GgufWriter.Weights(Rows * Cols, 5)));
        w.Add("blk.0.ffn_down.weight", GgmlTypes.Q4_0, M, GgufWriter.Q4_0(GgufWriter.Weights(Rows * Cols, 6)));
        w.Add("output.weight", GgmlTypes.Q8_0, M, GgufWriter.Q8_0(GgufWriter.Weights(Rows * Cols, 7)));
        return w;
    }

    public static GgufWriter WithF32(Func<float[], float[]> edit, string name = "blk.0.attn_v.weight")
    {
        var w = Good();
        w.Add(name, GgmlTypes.F32, M, GgufWriter.F32(edit(GgufWriter.Weights(Rows * Cols, 9))));
        return w;
    }

    public static GgufWriter NaN() => WithF32(v => { v[1234] = float.NaN; return v; });
    public static GgufWriter Inf() => WithF32(v => { v[77] = float.PositiveInfinity; return v; });

    /// <summary>One weight ~1,500x the median (median |w| of N(0,0.02) is ~0.0135).</summary>
    public static GgufWriter ExtremeWarn() => WithF32(v => { v[500] = 0.0135f * 6000; return v; });
    public static GgufWriter ExtremeBad() => WithF32(v => { v[500] = 0.0135f * 1_000_000; return v; });

    /// <summary>60% of the blocks in one tensor are zero.</summary>
    public static GgufWriter ZeroBlocks() => WithF32(v => { Array.Clear(v, 0, (int)(v.Length * 0.6)); return v; });

    public static GgufWriter ZeroTensors()
    {
        var w = Good();
        for (int i = 0; i < 3; i++) w.Add($"blk.1.zero{i}.weight", GgmlTypes.F16, M, new byte[Rows * Cols * 2]);
        return w;
    }

    public static GgufWriter Q8ScaleNaN()
    {
        var w = Good();
        var q = GgufWriter.Q8_0(GgufWriter.Weights(Rows * Cols, 11));
        GgufWriter.PutHalf(q, 34 * 10, float.NaN);
        w.Add("blk.0.attn_output.weight", GgmlTypes.Q8_0, M, q);
        return w;
    }

    /// <summary>Labeled Q4_K_M in metadata but the matrices are Q8_0.</summary>
    public static GgufWriter LabelMismatch()
    {
        var w = Good();
        w.Kv.RemoveAll(k => k.Key == "general.file_type");
        w.U32("general.file_type", 15);
        return w;
    }

    /// <summary>A model in IQ1_M (values not decoded) with healthy layout.</summary>
    public static GgufWriter LayoutOnly()
    {
        var w = Base("IQ1_M", 31);
        var rng = new Random(3);
        var data = new byte[(Rows * Cols / 256) * 56]; rng.NextBytes(data);
        w.Add("blk.0.attn_q.weight", GgmlTypes.IQ1_M, M, data);
        return w;
    }

    /// <summary>IQ2_XXS matrix (scale-checked) with one NaN block scale.</summary>
    public static GgufWriter IqScaleNaN()
    {
        var w = Base("IQ2_XXS", 19);
        int nb = Rows * Cols / 256;
        var data = new byte[nb * 66];
        var rng = new Random(4); rng.NextBytes(data);
        for (int b = 0; b < nb; b++) GgufWriter.PutHalf(data, b * 66, 0.01f + 0.001f * b);
        GgufWriter.PutHalf(data, 66 * 5, float.NaN);
        w.Add("blk.0.attn_q.weight", GgmlTypes.IQ2_XXS, M, data);
        return w;
    }

    public static GgufWriter IqGood()
    {
        var w = Base("IQ2_XXS", 19);
        int nb = Rows * Cols / 256;
        var data = new byte[nb * 66];
        var rng = new Random(4); rng.NextBytes(data);
        for (int b = 0; b < nb; b++) GgufWriter.PutHalf(data, b * 66, 0.01f + 0.001f * b);
        w.Add("blk.0.attn_q.weight", GgmlTypes.IQ2_XXS, M, data);
        return w;
    }

    public static GgufWriter Misaligned()
    {
        var w = Base();
        w.Add("blk.0.attn_q.weight", GgmlTypes.Q8_0, M, GgufWriter.Q8_0(GgufWriter.Weights(Rows * Cols, 2)));
        w.Add("blk.0.attn_k.weight", GgmlTypes.Q8_0, M, GgufWriter.Q8_0(GgufWriter.Weights(Rows * Cols, 3)), offset: (ulong)(Rows * Cols / 32 * 34) + 40);
        return w;
    }

    /// <summary>Vision-style position embedding: max ~0.3, median ~2e-6 (~150k x). Must stay GOOD under the abs-floor rule.</summary>
    public static GgufWriter PositionEmbeddingTinyMedian()
    {
        var w = Base("F32", 0);
        int n = 64 * 256; // 16384
        var v = new float[n];
        for (int i = 0; i < n; i++) v[i] = 2e-6f;
        v[0] = 0.3066f;
        w.Add("v.position_embd.weight", GgmlTypes.F32, new ulong[] { 256, 64 }, GgufWriter.F32(v));
        return w;
    }

    /// <summary>3-D MoE expert tensor with 60% zero blocks; quick mode should emit info, not a warning.</summary>
    public static GgufWriter MoeExpertZeros()
    {
        var w = Base("F32", 0);
        int experts = 8, rows = 64, cols = 256;
        var v = GgufWriter.Weights(experts * rows * cols, 21);
        Array.Clear(v, 0, (int)(v.Length * 0.6));
        w.Add("blk.0.ffn_gate_exps.weight", GgmlTypes.F32, new ulong[] { (ulong)cols, (ulong)rows, (ulong)experts }, GgufWriter.F32(v));
        return w;
    }

    /// <summary>Metadata says Q3_K_S but weights are IQ3_XXS; same 3-bit family, so no label-actual warning.</summary>
    public static GgufWriter LabelQ3ButIq3()
    {
        var w = Base("IQ3_XXS", 11); // file_type 11 = Q3_K_S
        int n = Rows * Cols; // 16384, divisible by 256
        int nb = n / 256;
        var data = new byte[nb * 98];
        var rng = new Random(9); rng.NextBytes(data);
        for (int b = 0; b < nb; b++) GgufWriter.PutHalf(data, b * 98, 0.01f + 0.0001f * b);
        w.Add("blk.0.attn_q.weight", GgmlTypes.IQ3_XXS, M, data);
        return w;
    }

    /// <summary>NVFP4 layout-only tensor (type id 40) with a healthy size.</summary>
    public static GgufWriter Nvfp4Layout()
    {
        var w = Base("NVFP4", 39);
        int n = 64 * 64; // divisible by 64
        var data = new byte[(n / 64) * 36];
        new Random(11).NextBytes(data);
        w.Add("blk.0.ssm_in.weight", GgmlTypes.NVFP4, new ulong[] { 64, 64 }, data);
        return w;
    }

    public static GgufWriter Overlap()
    {
        var w = Base();
        w.Add("blk.0.attn_q.weight", GgmlTypes.Q8_0, M, GgufWriter.Q8_0(GgufWriter.Weights(Rows * Cols, 2)));
        w.Add("blk.0.attn_k.weight", GgmlTypes.Q8_0, M, GgufWriter.Q8_0(GgufWriter.Weights(Rows * Cols, 3)), offset: 1024);
        return w;
    }

    public static (string Name, byte[] Data)[] Split(int parts = 2)
    {
        var all = Good().Tensors;
        var list = new List<(string, byte[])>();
        int per = (all.Count + parts - 1) / parts;
        for (int p = 0; p < parts; p++)
        {
            var w = Base();
            w.U16("split.no", (ushort)p).U16("split.count", (ushort)parts).I32("split.tensors.count", all.Count);
            foreach (var t in all.Skip(p * per).Take(per)) w.Add(t.Name, t.TypeId, t.Dims, t.Data);
            list.Add(($"synthetic-Q8_0-{p + 1:D5}-of-{parts:D5}.gguf", w.Build()));
        }
        return list.ToArray();
    }

    /// <summary>The fixture set committed under test/fixtures for manual QA runs.</summary>
    public static IEnumerable<(string Name, byte[] Data)> All()
    {
        yield return ("good-mixed-Q8_0.gguf", Good().Build());
        yield return ("bad-nan-f32.gguf", NaN().Build());
        yield return ("bad-inf-f32.gguf", Inf().Build());
        yield return ("bad-nan-scale-q8_0.gguf", Q8ScaleNaN().Build());
        yield return ("warn-extreme-6000x.gguf", ExtremeWarn().Build());
        yield return ("good-position-embd-tiny-median.gguf", PositionEmbeddingTinyMedian().Build());
        yield return ("info-moe-zero-exps.gguf", MoeExpertZeros().Build());
        yield return ("good-label-Q3_K_S-but-iq3.gguf", LabelQ3ButIq3().Build());
        yield return ("good-layout-nvfp4.gguf", Nvfp4Layout().Build());
        yield return ("bad-extreme-1e6x.gguf", ExtremeBad().Build());
        yield return ("warn-zero-blocks.gguf", ZeroBlocks().Build());
        yield return ("bad-zero-tensors.gguf", ZeroTensors().Build());
        var good = Good().Build();
        yield return ("bad-truncated.gguf", good[..(good.Length - 5000)]);
        yield return ("bad-truncated-header.gguf", good[..200]);
        var magic = (byte[])good.Clone(); magic[0] = (byte)'X';
        yield return ("bad-not-gguf.gguf", magic);
        yield return ("bad-misaligned.gguf", Misaligned().Build());
        yield return ("bad-overlap.gguf", Overlap().Build());
        yield return ("warn-label-Q4_K_M-but-q8.gguf", LabelMismatch().Build());
        yield return ("good-layout-only-IQ1_M.gguf", LayoutOnly().Build());
        yield return ("bad-iq2_xxs-nan-scale.gguf", IqScaleNaN().Build());
        foreach (var s in Split(2)) yield return s;
    }
}
