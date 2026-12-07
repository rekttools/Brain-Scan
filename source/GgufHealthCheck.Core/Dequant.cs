using System.Buffers.Binary;

namespace GgufHealthCheck.Core;

/// <summary>
/// Turns raw ggml blocks into float values. Formulas follow the public ggml reference
/// dequantizers. Only types with <see cref="CheckDepth.Values"/> are supported here.
/// </summary>
public static class Dequant
{
    private static readonly sbyte[] KValuesIq4Nl = { -127, -104, -83, -65, -49, -35, -22, -10, 1, 13, 25, 38, 53, 69, 89, 113 };

    public static float Half(ReadOnlySpan<byte> b) => (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(b));
    public static float BHalf(ReadOnlySpan<byte> b) => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadUInt16LittleEndian(b) << 16);

    public static bool CanDecode(int typeId) => GgmlTypes.Get(typeId)?.Depth == CheckDepth.Values;

    /// <summary>
    /// Decodes whole blocks from <paramref name="src"/> into <paramref name="dst"/>.
    /// src length must be a multiple of the type size; dst must hold blocks * blockSize floats.
    /// </summary>
    public static void Decode(int typeId, ReadOnlySpan<byte> src, Span<float> dst)
    {
        var t = GgmlTypes.Get(typeId) ?? throw new NotSupportedException($"Unknown type {typeId}");
        if (t.Depth != CheckDepth.Values) throw new NotSupportedException($"{t.Name} values cannot be decoded");
        if (src.Length % t.TypeSize != 0) throw new ArgumentException("Source is not a whole number of blocks");
        int blocks = src.Length / t.TypeSize;
        if (dst.Length < blocks * t.BlockSize) throw new ArgumentException("Destination too small");

        for (int b = 0; b < blocks; b++)
        {
            var s = src.Slice(b * t.TypeSize, t.TypeSize);
            var y = dst.Slice(b * t.BlockSize, t.BlockSize);
            switch (typeId)
            {
                case GgmlTypes.F32: y[0] = BinaryPrimitives.ReadSingleLittleEndian(s); break;
                case GgmlTypes.F16: y[0] = Half(s); break;
                case GgmlTypes.BF16: y[0] = BHalf(s); break;
                case GgmlTypes.F64: y[0] = (float)BinaryPrimitives.ReadDoubleLittleEndian(s); break;
                case GgmlTypes.Q4_0: Q4_0(s, y); break;
                case GgmlTypes.Q4_1: Q4_1(s, y); break;
                case GgmlTypes.Q5_0: Q5_0(s, y); break;
                case GgmlTypes.Q5_1: Q5_1(s, y); break;
                case GgmlTypes.Q8_0: Q8_0(s, y); break;
                case GgmlTypes.Q2_K: Q2_K(s, y); break;
                case GgmlTypes.Q3_K: Q3_K(s, y); break;
                case GgmlTypes.Q4_K: Q4_K(s, y); break;
                case GgmlTypes.Q5_K: Q5_K(s, y); break;
                case GgmlTypes.Q6_K: Q6_K(s, y); break;
                case GgmlTypes.IQ4_NL: IQ4_NL(s, y); break;
                case GgmlTypes.IQ4_XS: IQ4_XS(s, y); break;
                default: throw new NotSupportedException(t.Name);
            }
        }
    }

    private static void Q4_0(ReadOnlySpan<byte> s, Span<float> y)
    {
        float d = Half(s); var qs = s.Slice(2, 16);
        for (int j = 0; j < 16; j++)
        {
            y[j] = ((qs[j] & 0x0F) - 8) * d;
            y[j + 16] = ((qs[j] >> 4) - 8) * d;
        }
    }

    private static void Q4_1(ReadOnlySpan<byte> s, Span<float> y)
    {
        float d = Half(s); float m = Half(s[2..]); var qs = s.Slice(4, 16);
        for (int j = 0; j < 16; j++)
        {
            y[j] = (qs[j] & 0x0F) * d + m;
            y[j + 16] = (qs[j] >> 4) * d + m;
        }
    }

    private static void Q5_0(ReadOnlySpan<byte> s, Span<float> y)
    {
        float d = Half(s); uint qh = BinaryPrimitives.ReadUInt32LittleEndian(s[2..]); var qs = s.Slice(6, 16);
        for (int j = 0; j < 16; j++)
        {
            int xh0 = (int)(((qh >> j) << 4) & 0x10);
            int xh1 = (int)((qh >> (j + 12)) & 0x10);
            y[j] = (((qs[j] & 0x0F) | xh0) - 16) * d;
            y[j + 16] = (((qs[j] >> 4) | xh1) - 16) * d;
        }
    }

    private static void Q5_1(ReadOnlySpan<byte> s, Span<float> y)
    {
        float d = Half(s); float m = Half(s[2..]); uint qh = BinaryPrimitives.ReadUInt32LittleEndian(s[4..]); var qs = s.Slice(8, 16);
        for (int j = 0; j < 16; j++)
        {
            int xh0 = (int)(((qh >> j) << 4) & 0x10);
            int xh1 = (int)((qh >> (j + 12)) & 0x10);
            y[j] = ((qs[j] & 0x0F) | xh0) * d + m;
            y[j + 16] = ((qs[j] >> 4) | xh1) * d + m;
        }
    }

    private static void Q8_0(ReadOnlySpan<byte> s, Span<float> y)
    {
        float d = Half(s);
        for (int j = 0; j < 32; j++) y[j] = (sbyte)s[2 + j] * d;
    }

    private static void ScaleMinK4(int j, ReadOnlySpan<byte> q, out int sc, out int m)
    {
        if (j < 4) { sc = q[j] & 63; m = q[j + 4] & 63; }
        else
        {
            sc = (q[j + 4] & 0xF) | ((q[j - 4] >> 6) << 4);
            m = (q[j + 4] >> 4) | ((q[j] >> 6) << 4);
        }
    }

    // block_q2_K: scales[16], qs[64], d, dmin
    private static void Q2_K(ReadOnlySpan<byte> s, Span<float> y)
    {
        var scales = s[..16]; var q = s.Slice(16, 64);
        float d = Half(s[80..]); float min = Half(s[82..]);
        int yi = 0, isx = 0, qo = 0;
        for (int n = 0; n < 256; n += 128)
        {
            int shift = 0;
            for (int j = 0; j < 4; j++)
            {
                int sc = scales[isx++]; float dl = d * (sc & 0xF), ml = min * (sc >> 4);
                for (int l = 0; l < 16; l++) y[yi++] = dl * ((q[qo + l] >> shift) & 3) - ml;
                sc = scales[isx++]; dl = d * (sc & 0xF); ml = min * (sc >> 4);
                for (int l = 0; l < 16; l++) y[yi++] = dl * ((q[qo + l + 16] >> shift) & 3) - ml;
                shift += 2;
            }
            qo += 32;
        }
    }

    // block_q3_K: hmask[32], qs[64], scales[12], d
    private static void Q3_K(ReadOnlySpan<byte> s, Span<float> y)
    {
        var hm = s[..32]; var q = s.Slice(32, 64); var sc12 = s.Slice(96, 12);
        float dAll = Half(s[108..]);
        const uint kmask1 = 0x03030303, kmask2 = 0x0f0f0f0f;
        uint a0 = BinaryPrimitives.ReadUInt32LittleEndian(sc12);
        uint a1 = BinaryPrimitives.ReadUInt32LittleEndian(sc12[4..]);
        uint tmp = BinaryPrimitives.ReadUInt32LittleEndian(sc12[8..]);
        uint b2 = ((a0 >> 4) & kmask2) | (((tmp >> 4) & kmask1) << 4);
        uint b3 = ((a1 >> 4) & kmask2) | (((tmp >> 6) & kmask1) << 4);
        uint b0 = (a0 & kmask2) | (((tmp >> 0) & kmask1) << 4);
        uint b1 = (a1 & kmask2) | (((tmp >> 2) & kmask1) << 4);
        Span<sbyte> scales = stackalloc sbyte[16];
        uint[] aux = { b0, b1, b2, b3 };
        for (int i = 0; i < 16; i++) scales[i] = (sbyte)(byte)(aux[i / 4] >> (8 * (i % 4)));

        int yi = 0, isx = 0, qo = 0; int m = 1;
        for (int n = 0; n < 256; n += 128)
        {
            int shift = 0;
            for (int j = 0; j < 4; j++)
            {
                float dl = dAll * (scales[isx++] - 32);
                for (int l = 0; l < 16; l++) y[yi++] = dl * (((q[qo + l] >> shift) & 3) - ((hm[l] & m) != 0 ? 0 : 4));
                dl = dAll * (scales[isx++] - 32);
                for (int l = 0; l < 16; l++) y[yi++] = dl * (((q[qo + l + 16] >> shift) & 3) - ((hm[l + 16] & m) != 0 ? 0 : 4));
                shift += 2; m <<= 1;
            }
            qo += 32;
        }
    }

    // block_q4_K: d, dmin, scales[12], qs[128]
    private static void Q4_K(ReadOnlySpan<byte> s, Span<float> y)
    {
        float d = Half(s); float min = Half(s[2..]); var scales = s.Slice(4, 12); var q = s.Slice(16, 128);
        int yi = 0, isx = 0, qo = 0;
        for (int j = 0; j < 256; j += 64)
        {
            ScaleMinK4(isx, scales, out int sc, out int mm); float d1 = d * sc, m1 = min * mm;
            ScaleMinK4(isx + 1, scales, out sc, out mm); float d2 = d * sc, m2 = min * mm;
            for (int l = 0; l < 32; l++) y[yi++] = d1 * (q[qo + l] & 0xF) - m1;
            for (int l = 0; l < 32; l++) y[yi++] = d2 * (q[qo + l] >> 4) - m2;
            qo += 32; isx += 2;
        }
    }

    // block_q5_K: d, dmin, scales[12], qh[32], qs[128]
    private static void Q5_K(ReadOnlySpan<byte> s, Span<float> y)
    {
        float d = Half(s); float min = Half(s[2..]); var scales = s.Slice(4, 12); var qh = s.Slice(16, 32); var ql = s.Slice(48, 128);
        int yi = 0, isx = 0, qo = 0; int u1 = 1, u2 = 2;
        for (int j = 0; j < 256; j += 64)
        {
            ScaleMinK4(isx, scales, out int sc, out int mm); float d1 = d * sc, m1 = min * mm;
            ScaleMinK4(isx + 1, scales, out sc, out mm); float d2 = d * sc, m2 = min * mm;
            for (int l = 0; l < 32; l++) y[yi++] = d1 * ((ql[qo + l] & 0xF) + ((qh[l] & u1) != 0 ? 16 : 0)) - m1;
            for (int l = 0; l < 32; l++) y[yi++] = d2 * ((ql[qo + l] >> 4) + ((qh[l] & u2) != 0 ? 16 : 0)) - m2;
            qo += 32; isx += 2; u1 <<= 2; u2 <<= 2;
        }
    }

    // block_q6_K: ql[128], qh[64], scales[16] (int8), d
    private static void Q6_K(ReadOnlySpan<byte> s, Span<float> y)
    {
        var ql = s[..128]; var qh = s.Slice(128, 64); var sc = s.Slice(192, 16); float d = Half(s[208..]);
        int yo = 0, lo = 0, ho = 0, so = 0;
        for (int n = 0; n < 256; n += 128)
        {
            for (int l = 0; l < 32; l++)
            {
                int isx = l / 16;
                int q1 = (sbyte)((ql[lo + l] & 0xF) | (((qh[ho + l] >> 0) & 3) << 4)) - 32;
                int q2 = (sbyte)((ql[lo + l + 32] & 0xF) | (((qh[ho + l] >> 2) & 3) << 4)) - 32;
                int q3 = (sbyte)((ql[lo + l] >> 4) | (((qh[ho + l] >> 4) & 3) << 4)) - 32;
                int q4 = (sbyte)((ql[lo + l + 32] >> 4) | (((qh[ho + l] >> 6) & 3) << 4)) - 32;
                y[yo + l] = d * (sbyte)sc[so + isx] * q1;
                y[yo + l + 32] = d * (sbyte)sc[so + isx + 2] * q2;
                y[yo + l + 64] = d * (sbyte)sc[so + isx + 4] * q3;
                y[yo + l + 96] = d * (sbyte)sc[so + isx + 6] * q4;
            }
            yo += 128; lo += 64; ho += 32; so += 8;
        }
    }

    private static void IQ4_NL(ReadOnlySpan<byte> s, Span<float> y)
    {
        float d = Half(s); var qs = s.Slice(2, 16);
        for (int j = 0; j < 16; j++)
        {
            y[j] = d * KValuesIq4Nl[qs[j] & 0xF];
            y[j + 16] = d * KValuesIq4Nl[qs[j] >> 4];
        }
    }

    // block_iq4_xs: d, scales_h (u16), scales_l[4], qs[128]
    private static void IQ4_XS(ReadOnlySpan<byte> s, Span<float> y)
    {
        float d = Half(s); int sh = BinaryPrimitives.ReadUInt16LittleEndian(s[2..]); var sl = s.Slice(4, 4); var qs = s.Slice(8, 128);
        for (int ib = 0; ib < 8; ib++)
        {
            int ls = ((sl[ib / 2] >> (4 * (ib % 2))) & 0xF) | (((sh >> (2 * ib)) & 3) << 4);
            float dl = d * (ls - 32);
            for (int j = 0; j < 16; j++)
            {
                y[ib * 32 + j] = dl * KValuesIq4Nl[qs[ib * 16 + j] & 0xF];
                y[ib * 32 + j + 16] = dl * KValuesIq4Nl[qs[ib * 16 + j] >> 4];
            }
        }
    }

    /// <summary>Reads the per-block scale for "scales only" types.</summary>
    public static float BlockScale(GgmlTypeInfo t, ReadOnlySpan<byte> block) => Half(block[t.ScaleOffset..]);
}
