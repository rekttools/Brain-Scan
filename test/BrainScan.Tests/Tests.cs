using System.Buffers.Binary;
using System.Security.Cryptography;
using BrainScan.Cli;
using BrainScan.Core;

namespace BrainScan.Tests;

public static partial class Tests
{
    // ---------- helpers ----------
    private static string TmpRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "BrainScan.Tests.csproj"))) dir = dir.Parent;
            var root = dir is null ? Path.Combine(Path.GetTempPath(), "brainscan-tests") : Path.Combine(dir.Parent!.FullName, "_tmp");
            Directory.CreateDirectory(root);
            return root;
        }
    }

    private static string Dir(string name) { var d = Path.Combine(TmpRoot, name); Directory.CreateDirectory(d); return d; }

    private static string Write(string name, byte[] data, string? dir = null)
    {
        var p = Path.Combine(dir ?? Dir("files"), name);
        File.WriteAllBytes(p, data);
        return p;
    }

    private static ModelReport ScanBytes(string name, byte[] data, ScanOptions? o = null) => HealthScanner.Scan(Write(name, data), o ?? new ScanOptions());

    private static void Eq<T>(T expected, T actual, string what = "")
    { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what} expected {expected}, got {actual}"); }
    private static void True(bool c, string what) { if (!c) throw new Exception(what); }
    private static void Near(double e, double a, double tol, string what) { if (Math.Abs(e - a) > tol) throw new Exception($"{what}: expected {e}, got {a}"); }
    private static void Has(ModelReport r, string code, Severity? s = null)
    { if (!r.Findings.Any(f => f.Code == code && (s is null || f.Severity == s))) throw new Exception($"missing finding {code} ({s}); got: {string.Join(" | ", r.Findings.Select(f => f.Code + ":" + f.Severity))}"); }
    private static void HasNot(ModelReport r, string code)
    { if (r.Findings.Any(f => f.Code == code)) throw new Exception($"unexpected finding {code}: {r.Findings.First(f => f.Code == code).Message}"); }

    private static (int Code, string Out, string Err) Cli(params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        int c = CliApp.Run(args, o, e);
        return (c, o.ToString(), e.ToString());
    }

    // ---------- parser ----------
    public static void Parser_ReadsHeaderMetadataAndTensors()
    {
        var bytes = Fixtures.Good().Build();
        var g = GgufFile.Read(new MemoryStream(bytes));
        Eq(3u, g.Version, "version");
        Eq(8, g.Tensors.Count, "tensors");
        Eq("llama", g.Metadata["general.architecture"] as string, "arch");
        Eq(7u, (uint)g.Metadata["general.file_type"]!, "file_type");
        True(g.Metadata["tokenizer.ggml.tokens"] is GgufArraySummary { Count: 4 }, "array summary");
        Eq(0L, g.DataOffset % 32, "data aligned");
        Eq("blk.0.ffn_up.weight", g.Tensors[4].Name, "name");
        Eq((long)Fixtures.Rows * Fixtures.Cols * 2, g.Tensors[4].ByteSize, "F16 size");
    }

    public static void Parser_Version2AndCustomAlignment()
    {
        var w = Fixtures.Good(); w.Version = 2; w.Alignment = 64; w.WriteAlignmentKey = true;
        var g = GgufFile.Read(new MemoryStream(w.Build()));
        Eq(2u, g.Version, "v2"); Eq(64u, g.Alignment, "alignment"); Eq(0L, g.DataOffset % 64, "aligned");
        var r = ScanBytes("v2-align64.gguf", w.Build());
        Eq(Verdict.Good, r.Verdict, "verdict");
    }

    public static void Parser_RejectsBadMagicAndV1()
    {
        var b = Fixtures.Good().Build(); b[0] = (byte)'X';
        try { GgufFile.Read(new MemoryStream(b)); throw new Exception("no throw"); } catch (GgufFormatException ex) { True(ex.Message.Contains("Not a GGUF"), ex.Message); }
        var b1 = Fixtures.Good().Build(); BinaryPrimitives.WriteUInt32LittleEndian(b1.AsSpan(4), 1);
        try { GgufFile.Read(new MemoryStream(b1)); throw new Exception("no throw"); } catch (GgufFormatException ex) { True(ex.Message.Contains("version 1"), ex.Message); }
    }

    public static void Parser_AbsurdCountsAreDamage()
    {
        var b = Fixtures.Good().Build(); BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(8), ulong.MaxValue / 2);
        try { GgufFile.Read(new MemoryStream(b)); throw new Exception("no throw"); } catch (GgufFormatException ex) { True(ex.Message.Contains("damaged"), ex.Message); }
    }

    // ---------- dequant ----------
    public static void Dequant_FloatTypes()
    {
        var v = new float[] { 0f, 1f, -2.5f, 0.015625f };
        var o = new float[4];
        Dequant.Decode(GgmlTypes.F32, GgufWriter.F32(v), o); Eq(-2.5f, o[2], "f32");
        Dequant.Decode(GgmlTypes.F16, GgufWriter.F16(v), o); Eq(0.015625f, o[3], "f16");
        Dequant.Decode(GgmlTypes.BF16, GgufWriter.BF16(v), o); Eq(1f, o[1], "bf16");
    }

    public static void Dequant_Q8_0_RoundTrip()
    {
        var v = GgufWriter.Weights(64, 5);
        var o = new float[64];
        Dequant.Decode(GgmlTypes.Q8_0, GgufWriter.Q8_0(v), o);
        for (int i = 0; i < 64; i++) Near(v[i], o[i], 0.001, "q8_0 " + i);
    }

    public static void Dequant_Q4_0_RoundTrip()
    {
        var v = GgufWriter.Weights(64, 6);
        var o = new float[64];
        Dequant.Decode(GgmlTypes.Q4_0, GgufWriter.Q4_0(v), o);
        for (int i = 0; i < 64; i++) Near(v[i], o[i], 0.012, "q4_0 " + i);
    }

    public static void Dequant_Q4_1_Q5_0_Q5_1()
    {
        var o = new float[32];
        var b = new byte[20]; GgufWriter.PutHalf(b, 0, 0.5f); GgufWriter.PutHalf(b, 2, -1f); b[4] = 0x31; // y0 = 1*0.5-1, y16 = 3*0.5-1
        Dequant.Decode(GgmlTypes.Q4_1, b, o); Eq(-0.5f, o[0], "q4_1 y0"); Eq(0.5f, o[16], "q4_1 y16"); Eq(-1f, o[1], "q4_1 y1");
        var c = new byte[22]; GgufWriter.PutHalf(c, 0, 1f); c[2] = 0x01; c[6] = 0x0F; // qh bit0 -> y0 = (15|16)-16 = 15
        Dequant.Decode(GgmlTypes.Q5_0, c, o); Eq(15f, o[0], "q5_0 y0"); Eq(-16f, o[1], "q5_0 y1");
        var d = new byte[24]; GgufWriter.PutHalf(d, 0, 2f); GgufWriter.PutHalf(d, 2, 1f); d[4 + 2] = 0x01; // qh bit 16 -> y16 high bit
        d[8] = 0x20; // y16 low nibble 2
        Dequant.Decode(GgmlTypes.Q5_1, d, o); Eq(1f, o[0], "q5_1 y0"); Eq((2 | 16) * 2f + 1f, o[16], "q5_1 y16");
    }

    public static void Dequant_Q4_K_Q5_K()
    {
        var o = new float[256];
        var b = new byte[144];
        GgufWriter.PutHalf(b, 0, 0.5f); GgufWriter.PutHalf(b, 2, 0.25f);
        for (int j = 0; j < 4; j++) { b[4 + j] = 2; b[4 + 4 + j] = 1; } // sc=2,m=1 for sub-blocks 0..3
        for (int j = 0; j < 4; j++) b[4 + 8 + j] = 0x13;                   // sub-blocks 4..7: sc=3, m=1
        for (int l = 0; l < 128; l++) b[16 + l] = 0x53;                    // low nibble 3, high 5
        Dequant.Decode(GgmlTypes.Q4_K, b, o);
        Near(0.5 * 2 * 3 - 0.25, o[0], 1e-6, "q4k y0");
        Near(0.5 * 2 * 5 - 0.25, o[32], 1e-6, "q4k y32");
        Near(0.5 * 3 * 3 - 0.25, o[128], 1e-6, "q4k y128");
        var c = new byte[176];
        Array.Copy(b, c, 16);
        for (int l = 0; l < 32; l++) c[16 + l] = 0x01;                     // qh bit u1 for first 32
        for (int l = 0; l < 128; l++) c[48 + l] = 0x53;
        Dequant.Decode(GgmlTypes.Q5_K, c, o);
        Near(0.5 * 2 * (3 + 16) - 0.25, o[0], 1e-6, "q5k y0");
        Near(0.5 * 2 * 5 - 0.25, o[32], 1e-6, "q5k y32");
    }

    public static void Dequant_Q6_K()
    {
        var o = new float[256];
        var b = new byte[210];
        for (int i = 0; i < 16; i++) b[192 + i] = (byte)(sbyte)(i + 1);
        GgufWriter.PutHalf(b, 208, 0.5f);
        b[0] = 0x0F; // ql low nibble for y0 = 15, qh=0 -> q=15-32=-17
        b[128] = 0x03; // qh bits0-1 for l=0 -> +48 -> 63-32=31
        Dequant.Decode(GgmlTypes.Q6_K, b, o);
        Near(0.5 * 1 * 31, o[0], 1e-6, "q6k y0");
        Near(0.5 * 2 * -32, o[16], 1e-6, "q6k y16 (scale index 1)");
        Near(0.5 * 3 * -32, o[32], 1e-6, "q6k y32 (scale index 2)");
    }

    public static void Dequant_Q2_K_Q3_K()
    {
        var o = new float[256];
        var b = new byte[84];
        for (int i = 0; i < 16; i++) b[i] = 0x12;     // scale 2, min 1
        for (int i = 0; i < 64; i++) b[16 + i] = 0xE4; // 2-bit values 0,1,2,3 by shift
        GgufWriter.PutHalf(b, 80, 0.5f); GgufWriter.PutHalf(b, 82, 0.25f);
        Dequant.Decode(GgmlTypes.Q2_K, b, o);
        Near(0.5 * 2 * 0 - 0.25, o[0], 1e-6, "q2k y0 shift0");
        Near(0.5 * 2 * 1 - 0.25, o[32], 1e-6, "q2k y32 shift2");
        Near(0.5 * 2 * 3 - 0.25, o[96], 1e-6, "q2k y96 shift6");

        var c = new byte[110];
        for (int i = 0; i < 32; i++) c[i] = 0xFF;    // hmask all set -> no -4
        for (int i = 0; i < 64; i++) c[32 + i] = 0xE4;
        // all 16 scales = 34 -> (34-32)=2 : low nibbles 2 (0x22) in bytes 0..7, high bits 2 (0b10) in bytes 8..11
        for (int i = 0; i < 8; i++) c[96 + i] = 0x22;
        for (int i = 0; i < 4; i++) c[104 + i] = 0xAA;
        GgufWriter.PutHalf(c, 108, 0.5f);
        Dequant.Decode(GgmlTypes.Q3_K, c, o);
        Near(0.5 * 2 * 0, o[0], 1e-6, "q3k y0");
        Near(0.5 * 2 * 3, o[96], 1e-6, "q3k y96");
        for (int i = 0; i < 32; i++) c[i] = 0;        // hmask clear -> subtract 4
        Dequant.Decode(GgmlTypes.Q3_K, c, o);
        Near(0.5 * 2 * (1 - 4), o[32], 1e-6, "q3k y32 no hmask");
    }

    public static void Dequant_IQ4_NL_XS()
    {
        var o = new float[256];
        var b = new byte[18]; GgufWriter.PutHalf(b, 0, 1f); b[2] = 0xF0;
        Dequant.Decode(GgmlTypes.IQ4_NL, b, o); Eq(-127f, o[0], "iq4nl lo"); Eq(113f, o[16], "iq4nl hi");
        var c = new byte[136]; GgufWriter.PutHalf(c, 0, 0.5f);
        c[4] = 0x01; c[2] = 0x02; // ib0: low 1, high bits (2)<<4=32 -> ls=33 -> dl=0.5
        c[8] = 0x08;               // value idx 8 -> kvalue 1
        Dequant.Decode(GgmlTypes.IQ4_XS, c, o);
        Near(0.5 * 1, o[0], 1e-6, "iq4xs y0");
        Near(0.5 * -127, o[16], 1e-6, "iq4xs y16");
    }

    /// <summary>
    /// Deterministic golden inputs: random block bytes with sane half-precision scales.
    /// The decoded output of each was checked against the reference gguf-py dequantizers
    /// (bit-for-bit identical) and its SHA-256 recorded below.
    /// </summary>
    public static byte[] GoldenInput(int typeId)
    {
        var t = GgmlTypes.Get(typeId)!;
        var rng = new Random(1000 + typeId);
        var raw = new byte[t.TypeSize * 4];
        rng.NextBytes(raw);
        var offs = GoldenScaleOffsets[typeId];
        for (int b = 0; b < 4; b++)
            for (int k = 0; k < offs.Length; k++)
            {
                double v = 0.001 + rng.Next(0, 99_000) / 1_000_000.0;
                if (k > 0 && rng.Next(2) == 0) v = -v;
                GgufWriter.PutHalf(raw, b * t.TypeSize + offs[k], (float)v);
            }
        return raw;
    }

    public static readonly Dictionary<int, int[]> GoldenScaleOffsets = new()
    {
        [GgmlTypes.Q4_0] = new[] { 0 }, [GgmlTypes.Q4_1] = new[] { 0, 2 }, [GgmlTypes.Q5_0] = new[] { 0 }, [GgmlTypes.Q5_1] = new[] { 0, 2 },
        [GgmlTypes.Q8_0] = new[] { 0 }, [GgmlTypes.Q2_K] = new[] { 80, 82 }, [GgmlTypes.Q3_K] = new[] { 108 }, [GgmlTypes.Q4_K] = new[] { 0, 2 },
        [GgmlTypes.Q5_K] = new[] { 0, 2 }, [GgmlTypes.Q6_K] = new[] { 208 }, [GgmlTypes.IQ4_NL] = new[] { 0 }, [GgmlTypes.IQ4_XS] = new[] { 0 },
    };

    public static string GoldenOutputHash(int typeId)
    {
        var t = GgmlTypes.Get(typeId)!;
        var o = new float[4 * t.BlockSize];
        Dequant.Decode(typeId, GoldenInput(typeId), o);
        var bytes = new byte[o.Length * 4];
        for (int i = 0; i < o.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), o[i]);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static readonly Dictionary<int, string> GoldenHashes = new()
    {
        [GgmlTypes.Q4_0] = "52e38aa72e03263d676f66dcb19c2a0e0cb2d82b6c9660486fd66973ea972df6",
        [GgmlTypes.Q4_1] = "da5e1e54dc5c7185330552fcc450dc10103cf0a50d2bdd4f1b6bffc2e75afda3",
        [GgmlTypes.Q5_0] = "1f4d60d3a8ddb75b4c88e33aaadff9fb5e7510c2e38c202a8b755400b1725577",
        [GgmlTypes.Q5_1] = "d0abc2c6c8119aca5d1901c8f660b9d6424a1254a29b102020c53151599e0eb5",
        [GgmlTypes.Q8_0] = "01a5d36bd7b3259af14bbc1ddd5457ec2c11f9c894d9226846f92757e4b6682e",
        [GgmlTypes.Q2_K] = "98db615c81695959110f84746a85d31cea1ac900a8d2b3a13bf4e62c8bb9a37c",
        [GgmlTypes.Q3_K] = "5397d73e6c42d79521e585c7604f4fa7b5e86540ec260e547310663e7c3c6e03",
        [GgmlTypes.Q4_K] = "c0b5a71107e48f3c558960f0a5f37984f23b0737266994cea2882b8ec488dccc",
        [GgmlTypes.Q5_K] = "543e6456f1d713182c061495ac8f8ce97e8548d4e043088c9ef32baa724573ef",
        [GgmlTypes.Q6_K] = "bf8bc71a0ccfeadcab4c4db61b1998e400c089588cd1237b74b85fa0749dbe9f",
        [GgmlTypes.IQ4_NL] = "4034af7763c6e8d43d0e5f6a25596bb07e386bc82ff49b73c34937351e5f60f4",
        [GgmlTypes.IQ4_XS] = "6f316a1dffd4f79f6d9c1f9db9a0a32f74a9de2028316ca843a4848276f059cc",
    };

    public static void Dequant_MatchesReferenceGoldenVectors()
    {
        foreach (var (id, expected) in GoldenHashes)
            Eq(expected, GoldenOutputHash(id), GgmlTypes.NameOf(id) + " output hash");
        Eq(12, GoldenHashes.Count, "golden types");
    }

    // ---------- verdicts ----------
    public static void Good_File_IsGood()
    {
        var r = ScanBytes("good-mixed-Q8_0.gguf", Fixtures.Good().Build());
        Eq(Verdict.Good, r.Verdict, "verdict: " + string.Join(" | ", r.Findings));
        Eq(8, r.CountDepth(CheckDepth.Values), "all decoded");
        True(r.Info.ContainsKey("bits_per_weight"), "bpw");
    }

    public static void Good_File_IsGood_FullMode()
    {
        var r = ScanBytes("good-full.gguf", Fixtures.Good().Build(), new ScanOptions { Mode = ScanMode.Full });
        Eq(Verdict.Good, r.Verdict, "verdict");
    }

    public static void NaN_IsBad() { var r = ScanBytes("nan.gguf", Fixtures.NaN().Build()); Eq(Verdict.Bad, r.Verdict, "v"); Has(r, "nan-inf", Severity.Bad); True(r.Findings.Any(f => f.Tensor == "blk.0.attn_v.weight"), "names tensor"); }
    public static void Inf_IsBad() { var r = ScanBytes("inf.gguf", Fixtures.Inf().Build()); Eq(Verdict.Bad, r.Verdict, "v"); Has(r, "nan-inf"); }
    public static void Q8ScaleNaN_IsBad() { var r = ScanBytes("q8nan.gguf", Fixtures.Q8ScaleNaN().Build()); Eq(Verdict.Bad, r.Verdict, "v"); Has(r, "nan-inf"); }

    public static void Extreme6000x_IsWarning()
    {
        var r = ScanBytes("x6000.gguf", Fixtures.ExtremeWarn().Build());
        Eq(Verdict.Warning, r.Verdict, "v: " + string.Join(" | ", r.Findings));
        Has(r, "outlier", Severity.Warning);
        var t = r.Tensors.Single(t => t.Name == "blk.0.attn_v.weight");
        True(t.OutlierRatio > 5000 && t.OutlierRatio < 9000, "ratio " + t.OutlierRatio);
        True(t.MaxAbs >= 1.0, "abs floor met: " + t.MaxAbs);
    }

    public static void Extreme1e6x_IsBad() { var r = ScanBytes("x1e6.gguf", Fixtures.ExtremeBad().Build()); Eq(Verdict.Bad, r.Verdict, "v"); Has(r, "outlier", Severity.Bad); }

    public static void Thresholds_AreConfigurable()
    {
        var r = ScanBytes("x6000b.gguf", Fixtures.ExtremeWarn().Build(), new ScanOptions { WarnRatio = 20000, BadRatio = 100000 });
        Eq(Verdict.Good, r.Verdict, "raised threshold");
        r = ScanBytes("x6000c.gguf", Fixtures.ExtremeWarn().Build(), new ScanOptions { WarnRatio = 100, BadRatio = 1000 });
        Eq(Verdict.Bad, r.Verdict, "lowered threshold");
    }

    public static void NormTensors_SkipOutlierTest()
    {
        var w = Fixtures.Good();
        var norm = Enumerable.Repeat(0.01f, 8192).ToArray(); norm[3] = 500f;
        w.Add("blk.0.ffn_norm.weight", GgmlTypes.F32, new ulong[] { 8192 }, GgufWriter.F32(norm));
        var r = ScanBytes("norm.gguf", w.Build());
        HasNot(r, "outlier");
    }

    public static void PositionEmbedding_IsSkippedEvenAtHugeRatio()
    {
        var r = ScanBytes("pos.gguf", Fixtures.PositionEmbeddingTinyMedian().Build());
        Eq(Verdict.Good, r.Verdict, "v: " + string.Join(" | ", r.Findings));
        HasNot(r, "outlier");
        var t = r.Tensors.Single(t => t.Name == "v.position_embd.weight");
        True(t.OutlierRatio > 100_000, "ratio still huge: " + t.OutlierRatio);
        True(t.MaxAbs < 1.0, "abs under floor: " + t.MaxAbs);
    }

    public static void Outlier_RequiresAbsoluteFloor()
    {
        // Same 6000x spike, but scaled so maxAbs is 0.06 (< 1.0). Must stay Good under the default floor.
        var w = Fixtures.Good();
        var v = GgufWriter.Weights(Fixtures.Rows * Fixtures.Cols, 9, 0.00001f);
        v[500] = 0.06f; // ~6000x median ~1e-5
        w.Add("blk.0.attn_v.weight", GgmlTypes.F32, new ulong[] { Fixtures.Cols, Fixtures.Rows }, GgufWriter.F32(v));
        var r = ScanBytes("tinymax.gguf", w.Build());
        HasNot(r, "outlier");
        r = ScanBytes("tinymax-forced.gguf", w.Build(), new ScanOptions { OutlierMinAbs = 0.01 });
        Has(r, "outlier", Severity.Warning);
    }

    public static void MoeExpertZeros_AreAWarningWhenEveryBlockIsRead()
    {
        var r = ScanBytes("moe.gguf", Fixtures.MoeExpertZeros().Build());
        Eq(Verdict.Warning, r.Verdict, "v: " + string.Join(" | ", r.Findings));
        Has(r, "zero-blocks", Severity.Warning);
        HasNot(r, "zero-blocks-moe");
        var t = r.Tensors.Single();
        Eq(t.Bytes, t.BytesRead, "every expert byte is read");
        True(!t.Sampled, "not sampled");
    }

    public static void Label_Q3_And_IQ3_AreSameFamily()
    {
        var r = ScanBytes("q3iq3.gguf", Fixtures.LabelQ3ButIq3().Build());
        HasNot(r, "label-actual");
        Eq(Verdict.Good, r.Verdict, "v: " + string.Join(" | ", r.Findings));
        True(Labels.SameFamily("Q3_K_S", "IQ3_XXS"), "family helper");
        True(Labels.SameFamily("Q2_K", "IQ2_XS"), "2bit family");
        True(!Labels.SameFamily("Q4_K_M", "IQ3_S"), "4 vs 3");
    }

    public static void Nvfp4_IsLayoutOnlyNotUnknown()
    {
        var r = ScanBytes("nvfp4.gguf", Fixtures.Nvfp4Layout().Build());
        Eq(Verdict.Good, r.Verdict, "v: " + string.Join(" | ", r.Findings));
        HasNot(r, "unknown-type");
        Has(r, "coverage-layout", Severity.Info);
        Eq("NVFP4", GgmlTypes.NameOf(GgmlTypes.NVFP4), "name");
        Eq(64, GgmlTypes.Get(GgmlTypes.NVFP4)!.BlockSize, "block");
        Eq(36, GgmlTypes.Get(GgmlTypes.NVFP4)!.TypeSize, "type size");
    }

    public static void Overlap_BytesReadCountsOnce()
    {
        var bytes = Fixtures.Overlap().Build();
        var r = ScanBytes("ovl-bytes.gguf", bytes);
        Has(r, "overlap", Severity.Bad);
        True(r.BytesRead <= bytes.Length, $"bytes_read {r.BytesRead} > file {bytes.Length}");
        True(r.BytesRead > 0, "read something");
    }

    public static void ZeroBlocks_IsWarning() { var r = ScanBytes("zb.gguf", Fixtures.ZeroBlocks().Build()); Eq(Verdict.Warning, r.Verdict, "v: " + string.Join(" | ", r.Findings)); Has(r, "zero-blocks", Severity.Warning); }

    public static void ZeroBlocks_InEmbeddings_AreAllowed()
    {
        var w = Fixtures.Base();
        var v = GgufWriter.Weights(Fixtures.Rows * Fixtures.Cols, 1); Array.Clear(v, 0, v.Length * 6 / 10);
        w.Add("token_embd.weight", GgmlTypes.F32, new ulong[] { Fixtures.Cols, Fixtures.Rows }, GgufWriter.F32(v));
        var r = ScanBytes("embzero.gguf", w.Build());
        HasNot(r, "zero-blocks");
    }

    public static void ZeroTensors_IsBad() { var r = ScanBytes("zt.gguf", Fixtures.ZeroTensors().Build()); Eq(Verdict.Bad, r.Verdict, "v"); Has(r, "zero-tensors", Severity.Bad); Has(r, "zero-tensor", Severity.Warning); }

    public static void Truncated_IsBad()
    {
        var g = Fixtures.Good().Build();
        var r = ScanBytes("trunc.gguf", g[..(g.Length - 5000)]);
        Eq(Verdict.Bad, r.Verdict, "v"); Has(r, "truncated", Severity.Bad);
        True(r.Findings.First(f => f.Code == "truncated").Message.Contains("output.weight"), "names first missing tensor");
    }

    public static void TruncatedHeader_IsBad() { var g = Fixtures.Good().Build(); var r = ScanBytes("trunch.gguf", g[..200]); Eq(Verdict.Bad, r.Verdict, "v"); Has(r, "truncated-header"); }
    public static void NotGguf_IsBad() { var g = Fixtures.Good().Build(); g[1] = 0; var r = ScanBytes("magic.gguf", g); Eq(Verdict.Bad, r.Verdict, "v"); Has(r, "header"); }
    public static void Misaligned_IsBad() { var r = ScanBytes("mis.gguf", Fixtures.Misaligned().Build()); Eq(Verdict.Bad, r.Verdict, "v"); Has(r, "misaligned"); }
    public static void Overlap_IsBad() { var r = ScanBytes("ovl.gguf", Fixtures.Overlap().Build()); Eq(Verdict.Bad, r.Verdict, "v"); Has(r, "overlap"); }

    public static void ExtraBytes_IsWarning()
    {
        var g = Fixtures.Good().Build();
        var big = new byte[g.Length + 4096]; g.CopyTo(big, 0); for (int i = g.Length; i < big.Length; i++) big[i] = 0x55;
        var r = ScanBytes("extra.gguf", big); Eq(Verdict.Warning, r.Verdict, "v"); Has(r, "extra-bytes");
    }

    public static void DuplicateNames_IsBad()
    {
        var w = Fixtures.Good(); w.Add("blk.0.attn_q.weight", GgmlTypes.F32, new ulong[] { 32 }, new byte[128]);
        var r = ScanBytes("dup.gguf", w.Build()); Has(r, "duplicate", Severity.Bad);
    }

    public static void UnknownType_IsWarning()
    {
        var w = Fixtures.Good(); w.Add("blk.0.mystery.weight", 250, new ulong[] { 32 }, new byte[64]);
        var r = ScanBytes("unk.gguf", w.Build()); Has(r, "unknown-type", Severity.Warning);
    }

    public static void BadShape_IsBad()
    {
        var w = Fixtures.Good(); w.Add("blk.0.odd.weight", GgmlTypes.Q8_0, new ulong[] { 33 }, new byte[68]);
        var r = ScanBytes("shape.gguf", w.Build()); Has(r, "bad-shape", Severity.Bad);
    }

    public static void ZeroTail_IsBad()
    {
        var g = Fixtures.Good().Build();
        var t = GgufFile.Read(new MemoryStream(g));
        // Zero out the last two tensors entirely, like a pre-sized file whose download stopped.
        Array.Clear(g, (int)(t.DataOffset + (long)t.Tensors[^2].RelativeOffset), g.Length - (int)(t.DataOffset + (long)t.Tensors[^2].RelativeOffset));
        var r = ScanBytes("tail.gguf", g, new ScanOptions { TailZeroWarnBytes = 4096, TailZeroBadBytes = 16384 });
        Eq(Verdict.Bad, r.Verdict, "v"); Has(r, "zero-tail", Severity.Bad);
    }

    public static void LabelMismatch_IsWarning()
    {
        var r = ScanBytes("warn-label-Q4_K_M-but-q8.gguf", Fixtures.LabelMismatch().Build());
        Has(r, "label-actual", Severity.Warning);
        var r2 = ScanBytes("model-Q6_K.gguf", Fixtures.Good().Build());
        Has(r2, "label-mismatch", Severity.Warning);
        var r3 = ScanBytes("model-Q8_0.gguf", Fixtures.Good().Build());
        HasNot(r3, "label-mismatch"); HasNot(r3, "label-actual");
    }

    public static void Labels_FromFileName()
    {
        Eq("Q4_K_M", Labels.FromFileName("Qwen3-8B-Q4_K_M"), "q4km");
        Eq("IQ3_M", Labels.FromFileName("model.IQ3_M-00001-of-00003"), "iq3m");
        Eq("Q4_K", Labels.FromFileName("model-UD-Q4_K_XL"), "ud");
        Eq("BF16", Labels.FromFileName("x-bf16"), "bf16");
        Eq((string?)null, Labels.FromFileName("plainmodel"), "none");
    }

    public static void LayoutOnlyType_IsGoodWithNote()
    {
        var r = ScanBytes("iq1m.gguf", Fixtures.LayoutOnly().Build());
        Eq(Verdict.Good, r.Verdict, "v"); Has(r, "coverage-layout", Severity.Info);
    }

    public static void ScaleOnlyType_NaNScale_IsBad()
    {
        var r = ScanBytes("iqnan.gguf", Fixtures.IqScaleNaN().Build()); Eq(Verdict.Bad, r.Verdict, "v"); Has(r, "bad-scale");
        var g = ScanBytes("iqgood.gguf", Fixtures.IqGood().Build()); Eq(Verdict.Good, g.Verdict, "good iq: " + string.Join(" | ", g.Findings));
        Has(g, "coverage-scales", Severity.Info);
    }

    public static void ScaleOnlyType_ExtremeScale_IsFlagged()
    {
        var w = Fixtures.Base("IQ2_XXS", 19);
        int nb = 64 * 4; var data = new byte[nb * 66];
        new Random(4).NextBytes(data);
        for (int b = 0; b < nb; b++) GgufWriter.PutHalf(data, b * 66, 0.01f);
        GgufWriter.PutHalf(data, 66 * 7, 60000f);
        w.Add("blk.0.attn_q.weight", GgmlTypes.IQ2_XXS, new ulong[] { 256, 256 }, data);
        var r = ScanBytes("iqext.gguf", w.Build()); Has(r, "outlier", Severity.Bad);
    }

    // ---------- full read is the default ----------
    public static void DefaultScan_ReadsEveryTensorByteAndQuickIsRejected()
    {
        var w = Fixtures.Base();
        int n = 1 << 20;
        var v = GgufWriter.Weights(n, 21);
        v[n / 2] = float.NaN;
        w.Add("blk.0.big.weight", GgmlTypes.F32, new ulong[] { 1024, 1024 }, GgufWriter.F32(v));
        var bytes = w.Build();
        var r = ScanBytes("full-default.gguf", bytes);
        var t = r.Tensors.Single();
        Eq(ScanMode.Full, r.Mode, "mode");
        True(!t.Sampled, "not sampled");
        Eq((long)n * 4, t.BytesRead, "bytes read");
        Eq(1L, t.NaNCount, "nan past the old sample window");
        Has(r, "nan-inf", Severity.Bad);
        HasNot(r, "quick");

        var path = Write("full-default.gguf", bytes);
        var (qCode, _, qErr) = Cli("--quick", path);
        Eq(3, qCode, "plain --quick");
        True(qErr.Contains("Quick mode (--quick) was removed in 1.0.1", StringComparison.Ordinal), qErr);
        var (bothCode, _, bothErr) = Cli("--quick", "--full", path);
        Eq(3, bothCode, "--quick with --full");
        True(bothErr.Contains("Quick mode (--quick) was removed in 1.0.1", StringComparison.Ordinal), bothErr);
        var (checkCode, _, checkErr) = Cli("check", "--quick", path, "--no-ledger");
        Eq(3, checkCode, "check --quick");
        True(checkErr.Contains("Quick mode (--quick) was removed in 1.0.1", StringComparison.Ordinal), checkErr);
        var (checkBoth, _, checkBothErr) = Cli("check", path, "--quick", "--full", "--no-ledger");
        Eq(3, checkBoth, "check --quick and --full");
        True(checkBothErr.Contains("Quick mode (--quick) was removed in 1.0.1", StringComparison.Ordinal), checkBothErr);

        var (_, json, _) = Cli("--json", "--tensors", path);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var model = doc.RootElement.GetProperty("models")[0];
        Eq("full", model.GetProperty("mode").GetString(), "plain scan json mode");
        True(model.GetProperty("tensors")[0].GetProperty("sampled").GetBoolean() == false, "json sampled");
        Eq((long)n * 4, model.GetProperty("tensors")[0].GetProperty("bytes_read").GetInt64(), "json bytes");

        var opt = Opt();
        var report = RunCheck(path, opt);
        Eq(ScanMode.Full, report.Health.Mode, "check mode");
        True(!opt.Online && !opt.LoadTest && opt.PromptTests == "", "default check stays offline");
        Eq(new FileInfo(path).Length, report.Health.BytesHashed, "check hashes every byte");
        Eq((long)n * 4, report.Health.Tensors.Single().BytesRead, "check reads the tensor");
        True(!report.Health.Tensors.Single().Sampled, "check is not sampled");
    }

    // ---------- split sets ----------
    public static void Split_SetIsScannedAsOneModel()
    {
        var dir = Dir("split-ok");
        foreach (var (name, data) in Fixtures.Split(2)) Write(name, data, dir);
        var r = HealthScanner.Scan(Path.Combine(dir, "synthetic-Q8_0-00001-of-00002.gguf"));
        Eq(2, r.Files.Count, "files"); Eq(8, r.Tensors.Count, "tensors"); Eq(Verdict.Good, r.Verdict, "v: " + string.Join(" | ", r.Findings));
    }

    public static void Split_MissingPartIsBad()
    {
        var dir = Dir("split-missing");
        var parts = Fixtures.Split(3);
        Write(parts[0].Name, parts[0].Data, dir); Write(parts[2].Name, parts[2].Data, dir);
        var r = HealthScanner.Scan(Path.Combine(dir, parts[0].Name));
        Has(r, "split-missing", Severity.Bad);
    }

    public static void Split_MixedPartsAreBad()
    {
        var dir = Dir("split-mixed");
        var parts = Fixtures.Split(2);
        Write(parts[0].Name, parts[0].Data, dir);
        Write(parts[1].Name, parts[0].Data, dir); // part 1 copied over part 2
        var r = HealthScanner.Scan(Path.Combine(dir, parts[0].Name));
        Has(r, "split-order", Severity.Bad); Has(r, "duplicate", Severity.Bad);
    }

    // ---------- integrity ----------
    public static void Sha256_OllamaBlobNameIsChecked()
    {
        var g = Fixtures.Good().Build();
        var hash = Convert.ToHexString(SHA256.HashData(g)).ToLowerInvariant();
        var dir = Dir("blobs");
        var ok = Write("sha256-" + hash, g, dir);
        var r = HealthScanner.Scan(ok, new ScanOptions { HashFiles = true });
        Has(r, "sha256-match", Severity.Info);
        var bad = Write("sha256-" + new string('0', 64), g, dir);
        var r2 = HealthScanner.Scan(bad, new ScanOptions { HashFiles = true });
        Has(r2, "sha256-mismatch", Severity.Bad);
    }

    public static void Manifest_RoundTripAndTamperDetection()
    {
        var dir = Dir("manifest-model"); var outDir = Dir("manifest-out");
        var p = Write("m.gguf", Fixtures.Good().Build(), dir);
        var r = HealthScanner.Scan(p, new ScanOptions { HashTensors = true });
        True(r.ContentRoot is not null, "content root");
        var mpath = Path.Combine(outDir, "m.manifest.json");
        File.WriteAllText(mpath, Integrity.BuildManifest(r, "test").ToJsonString());
        var man = Integrity.ReadManifest(mpath);
        var again = HealthScanner.Scan(p, new ScanOptions { HashTensors = true });
        Integrity.Verify(again, man); Has(again, "manifest-ok"); Eq(Verdict.Good, again.Verdict, "v");

        // Tamper: flip one byte inside blk.0.attn_k.weight.
        var bytes = File.ReadAllBytes(p);
        var g = GgufFile.Read(new MemoryStream(bytes));
        var k = g.Tensors.Single(t => t.Name == "blk.0.attn_k.weight");
        bytes[g.DataOffset + (long)k.RelativeOffset + 100] ^= 0x01;
        var tp = Write("m-tampered.gguf", bytes, dir);
        var tr = HealthScanner.Scan(tp, new ScanOptions { HashTensors = true });
        Integrity.Verify(tr, man);
        Has(tr, "manifest-changed", Severity.Bad);
        Eq(1, tr.Findings.Count(f => f.Code == "manifest-changed"), "only one tensor changed");
        Eq("blk.0.attn_k.weight", tr.Findings.First(f => f.Code == "manifest-changed").Tensor, "names tensor");
        True(tr.ContentRoot != r.ContentRoot, "root differs");
    }

    public static void Compare_NamesChangedTensor()
    {
        var dir = Dir("compare");
        var a = Write("a.gguf", Fixtures.Good().Build(), dir);
        var bytes = Fixtures.Good().Build();
        var g = GgufFile.Read(new MemoryStream(bytes));
        var t = g.Tensors.Single(t => t.Name == "blk.0.ffn_up.weight");
        bytes[g.DataOffset + (long)t.RelativeOffset + 10] ^= 0x40;
        var b = Write("b.gguf", bytes, dir);
        var o = new ScanOptions { HashTensors = true };
        var rb = HealthScanner.Scan(b, o); Integrity.Compare(rb, HealthScanner.Scan(a, o));
        Eq("blk.0.ffn_up.weight", rb.Findings.Single(f => f.Code == "compare-changed").Tensor, "changed tensor");
    }

    // ---------- read-only guarantee ----------
    public static void Scan_NeverChangesTheFile_AndWorksWhileFileIsOpenForReading()
    {
        var p = Write("ro.gguf", Fixtures.NaN().Build());
        var before = SHA256.HashData(File.ReadAllBytes(p));
        var mtime = File.GetLastWriteTimeUtc(p);
        File.SetAttributes(p, FileAttributes.ReadOnly);
        try
        {
            using var other = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read);
            HealthScanner.Scan(p, new ScanOptions { Mode = ScanMode.Full, HashFiles = true, HashTensors = true });
        }
        finally { File.SetAttributes(p, FileAttributes.Normal); }
        True(before.AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(p))), "content unchanged");
        Eq(mtime, File.GetLastWriteTimeUtc(p), "mtime unchanged");
        Eq(1, Directory.GetFiles(Path.GetDirectoryName(p)!, "ro.gguf*").Length, "nothing written next to the model");
    }

    public static void Cancellation_Stops()
    {
        var p = Write("cancel.gguf", Fixtures.Good().Build());
        using var cts = new CancellationTokenSource(); cts.Cancel();
        try { HealthScanner.Scan(p, null, null, cts.Token); throw new Exception("no cancel"); } catch (OperationCanceledException) { }
    }

    public static void Progress_IsReported()
    {
        var p = Write("prog.gguf", Fixtures.Good().Build());
        int calls = 0;
        HealthScanner.Scan(p, null, new InlineProgress(_ => Interlocked.Increment(ref calls)));
        True(calls >= 8, "progress calls " + calls);
    }

    private sealed class InlineProgress(Action<ScanProgress> a) : IProgress<ScanProgress> { public void Report(ScanProgress v) => a(v); }

    // ---------- CLI ----------
    public static void Cli_ExitCodes()
    {
        var dir = Dir("cli");
        Eq(0, Cli(Write("good.gguf", Fixtures.Good().Build(), dir)).Code, "good");
        Eq(1, Cli(Write("warn.gguf", Fixtures.ExtremeWarn().Build(), dir)).Code, "warning");
        Eq(2, Cli(Write("bad.gguf", Fixtures.NaN().Build(), dir)).Code, "bad");
        Eq(3, Cli(Path.Combine(dir, "does-not-exist.gguf")).Code, "missing file");
        Eq(3, Cli("--bogus").Code, "bad option");
        Eq(3, Cli().Code, "no args");
        Eq(0, Cli("--help").Code, "help");
        Eq(2, Cli(dir).Code, "folder: worst wins");
    }

    public static void Cli_Json()
    {
        var dir = Dir("cli-json");
        var p = Write("bad.gguf", Fixtures.NaN().Build(), dir);
        var (code, outp, _) = Cli("--json", "--tensors", p);
        Eq(2, code, "code");
        var doc = System.Text.Json.JsonDocument.Parse(outp);
        Eq("BAD", doc.RootElement.GetProperty("overall").GetString(), "overall");
        var m = doc.RootElement.GetProperty("models")[0];
        Eq("bad.gguf", m.GetProperty("name").GetString(), "name only");
        True(!outp.Contains(dir), "no full paths in JSON");
        True(m.GetProperty("tensors").GetArrayLength() == 9, "tensors");
        True(m.GetProperty("findings").EnumerateArray().Any(f => f.GetProperty("code").GetString() == "nan-inf"), "finding");
    }

    public static void Cli_FolderIsNotRecursiveUnlessAsked()
    {
        var dir = Dir("cli-rec"); var sub = Path.Combine(dir, "sub"); Directory.CreateDirectory(sub);
        Write("good.gguf", Fixtures.Good().Build(), dir);
        Write("bad.gguf", Fixtures.NaN().Build(), sub);
        File.WriteAllText(Path.Combine(dir, "notes.txt"), "not a model");
        Eq(0, Cli(dir).Code, "top only");
        Eq(2, Cli("-r", dir).Code, "recursive");
    }

    public static void Cli_DetectsGgufWithoutExtension_AndGroupsSplits()
    {
        var dir = Dir("cli-detect");
        Write("sha256-abc", Fixtures.Good().Build(), dir);
        foreach (var (n, d) in Fixtures.Split(2)) Write(n, d, dir);
        var files = CliApp.CollectFiles(new[] { dir }, false, true);
        Eq(2, files.Count, "blob + one split set: " + string.Join(",", files.Select(Path.GetFileName)));
    }

    public static void Cli_RefusesToWriteNextToModel()
    {
        var dir = Dir("cli-out"); var outDir = Dir("cli-out-reports");
        var p = Write("good.gguf", Fixtures.Good().Build(), dir);
        var (code, _, err) = Cli("--report", Path.Combine(dir, "report.md"), p);
        Eq(3, code, "refused"); True(err.Contains("model folder"), err);
        True(!File.Exists(Path.Combine(dir, "report.md")), "not written");
        Eq(3, Cli("--manifest", p, p).Code, "refuse overwrite model");
        var rep = Path.Combine(outDir, "report.md"); if (File.Exists(rep)) File.WriteAllText(rep, "# Brain Scan report");
        Eq(0, Cli("--force", "--report", rep, p).Code, "elsewhere ok");
        True(File.ReadAllText(rep).Contains("GOOD"), "report content");
        Eq(3, Cli("--report", rep, p).Code, "no silent overwrite");
    }

    public static void Cli_ManifestThenVerify()
    {
        var dir = Dir("cli-man"); var outDir = Dir("cli-man-out");
        var p = Write("good.gguf", Fixtures.Good().Build(), dir);
        var man = Path.Combine(outDir, "good.manifest.json");
        Eq(0, Cli("--force", "--manifest", man, p).Code, "manifest");
        var (code, outp, _) = Cli("--verify", man, p);
        Eq(0, code, "verify"); True(outp.Contains("match the manifest"), outp);
        Eq(2, Cli("--verify", man, Write("nan.gguf", Fixtures.NaN().Build(), dir)).Code, "verify other");
    }
}
