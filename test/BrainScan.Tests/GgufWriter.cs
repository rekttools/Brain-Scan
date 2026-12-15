using System.Buffers.Binary;
using System.Text;
using BrainScan.Core;

namespace BrainScan.Tests;

/// <summary>Builds small synthetic GGUF files for tests. Never used on real models.</summary>
public sealed class GgufWriter
{
    public sealed record Tensor(string Name, int TypeId, ulong[] Dims, byte[] Data, ulong? ForceOffset = null);

    public uint Version { get; set; } = 3;
    public uint Alignment { get; set; } = 32;
    public bool WriteAlignmentKey { get; set; }
    public List<(string Key, GgufValueType Type, object Value)> Kv { get; } = new();
    public List<Tensor> Tensors { get; } = new();

    public GgufWriter Str(string k, string v) { Kv.Add((k, GgufValueType.String, v)); return this; }
    public GgufWriter U32(string k, uint v) { Kv.Add((k, GgufValueType.UInt32, v)); return this; }
    public GgufWriter U16(string k, ushort v) { Kv.Add((k, GgufValueType.UInt16, v)); return this; }
    public GgufWriter I32(string k, int v) { Kv.Add((k, GgufValueType.Int32, v)); return this; }
    public GgufWriter U64(string k, ulong v) { Kv.Add((k, GgufValueType.UInt64, v)); return this; }
    public GgufWriter I64(string k, long v) { Kv.Add((k, GgufValueType.Int64, v)); return this; }
    public GgufWriter F32(string k, float v) { Kv.Add((k, GgufValueType.Float32, v)); return this; }
    public GgufWriter F64(string k, double v) { Kv.Add((k, GgufValueType.Float64, v)); return this; }
    public GgufWriter Bool(string k, bool v) { Kv.Add((k, GgufValueType.Bool, v)); return this; }
    public GgufWriter StrArray(string k, string[] v) { Kv.Add((k, GgufValueType.Array, v)); return this; }
    public GgufWriter I32Array(string k, int[] v) { Kv.Add((k, GgufValueType.Array, v)); return this; }
    public GgufWriter Add(string name, int type, ulong[] dims, byte[] data, ulong? offset = null) { Tensors.Add(new(name, type, dims, data, offset)); return this; }

    public byte[] Build()
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(GgufFile.Magic);
        w.Write(Version);
        w.Write((ulong)Tensors.Count);
        var kv = new List<(string, GgufValueType, object)>(Kv);
        if (WriteAlignmentKey) kv.Add(("general.alignment", GgufValueType.UInt32, Alignment));
        w.Write((ulong)kv.Count);
        foreach (var (k, t, v) in kv)
        {
            WStr(w, k);
            w.Write((uint)t);
            switch (t)
            {
                case GgufValueType.String: WStr(w, (string)v); break;
                case GgufValueType.UInt32: w.Write((uint)v); break;
                case GgufValueType.UInt16: w.Write((ushort)v); break;
                case GgufValueType.Int32: w.Write((int)v); break;
                case GgufValueType.UInt64: w.Write((ulong)v); break;
                case GgufValueType.Int64: w.Write((long)v); break;
                case GgufValueType.Float32: w.Write((float)v); break;
                case GgufValueType.Float64: w.Write((double)v); break;
                case GgufValueType.Bool: w.Write((byte)((bool)v ? 1 : 0)); break;
                case GgufValueType.Array:
                    if (v is string[] arr)
                    {
                        w.Write((uint)GgufValueType.String); w.Write((ulong)arr.Length);
                        foreach (var s in arr) WStr(w, s);
                    }
                    else if (v is int[] ints)
                    {
                        w.Write((uint)GgufValueType.Int32); w.Write((ulong)ints.Length);
                        foreach (var n in ints) w.Write(n);
                    }
                    else throw new NotSupportedException();
                    break;
                default: throw new NotSupportedException();
            }
        }
        ulong off = 0;
        var offsets = new List<ulong>();
        foreach (var t in Tensors)
        {
            ulong o = t.ForceOffset ?? off;
            offsets.Add(o);
            off = Align(o + (ulong)t.Data.Length, Alignment);
            WStr(w, t.Name);
            w.Write((uint)t.Dims.Length);
            foreach (var d in t.Dims) w.Write(d);
            w.Write((uint)t.TypeId);
            w.Write(o);
        }
        w.Flush();
        long dataStart = (long)Align((ulong)ms.Length, Alignment);
        ms.SetLength(dataStart);
        for (int i = 0; i < Tensors.Count; i++)
        {
            long pos = dataStart + (long)offsets[i];
            if (ms.Length < pos) ms.SetLength(pos);
            ms.Position = pos;
            ms.Write(Tensors[i].Data);
        }
        long end = (long)Align((ulong)ms.Length, Alignment);
        ms.SetLength(end);
        return ms.ToArray();
    }

    private static ulong Align(ulong v, ulong a) => (v + a - 1) / a * a;
    private static void WStr(BinaryWriter w, string s) { var b = Encoding.UTF8.GetBytes(s); w.Write((ulong)b.Length); w.Write(b); }

    // ---- data helpers ----

    /// <summary>Deterministic, weight-like values (roughly normal, std ~0.02).</summary>
    public static float[] Weights(int n, int seed = 1, float std = 0.02f)
    {
        var rng = new Random(seed);
        var v = new float[n];
        for (int i = 0; i < n; i++)
        {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            v[i] = (float)(Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2) * std);
        }
        return v;
    }

    public static byte[] F32(float[] v) { var b = new byte[v.Length * 4]; for (int i = 0; i < v.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(i * 4), v[i]); return b; }
    public static byte[] F16(float[] v) { var b = new byte[v.Length * 2]; for (int i = 0; i < v.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(i * 2), BitConverter.HalfToUInt16Bits((Half)v[i])); return b; }
    public static byte[] BF16(float[] v) { var b = new byte[v.Length * 2]; for (int i = 0; i < v.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(i * 2), (ushort)(BitConverter.SingleToInt32Bits(v[i]) >>> 16)); return b; }
    public static void PutHalf(byte[] b, int at, float v) => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(at), BitConverter.HalfToUInt16Bits((Half)v));

    /// <summary>Reference Q8_0 quantizer (ggml style).</summary>
    public static byte[] Q8_0(float[] v)
    {
        int nb = v.Length / 32; var b = new byte[nb * 34];
        for (int i = 0; i < nb; i++)
        {
            float amax = 0; for (int j = 0; j < 32; j++) amax = Math.Max(amax, Math.Abs(v[i * 32 + j]));
            float d = amax / 127f, id = d != 0 ? 1f / d : 0;
            PutHalf(b, i * 34, d);
            for (int j = 0; j < 32; j++) b[i * 34 + 2 + j] = (byte)(sbyte)Math.Round(v[i * 32 + j] * id);
        }
        return b;
    }

    /// <summary>Reference Q4_0 quantizer (ggml style).</summary>
    public static byte[] Q4_0(float[] v)
    {
        int nb = v.Length / 32; var b = new byte[nb * 18];
        for (int i = 0; i < nb; i++)
        {
            float amax = 0, max = 0;
            for (int j = 0; j < 32; j++) { float x = v[i * 32 + j]; if (Math.Abs(x) > amax) { amax = Math.Abs(x); max = x; } }
            float d = max / -8f, id = d != 0 ? 1f / d : 0;
            PutHalf(b, i * 18, d);
            for (int j = 0; j < 16; j++)
            {
                int x0 = Math.Min(15, (int)(v[i * 32 + j] * id + 8.5f));
                int x1 = Math.Min(15, (int)(v[i * 32 + 16 + j] * id + 8.5f));
                b[i * 18 + 2 + j] = (byte)(x0 | (x1 << 4));
            }
        }
        return b;
    }
}
