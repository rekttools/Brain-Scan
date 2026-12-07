using System.Text;

namespace GgufHealthCheck.Core;

/// <summary>Raised when the GGUF header cannot be parsed.</summary>
public sealed class GgufFormatException : Exception
{
    public bool Truncated { get; }
    public GgufFormatException(string message, bool truncated = false) : base(message) => Truncated = truncated;
}

/// <summary>Summary of a metadata array (arrays such as token lists are not kept in memory).</summary>
public sealed record GgufArraySummary(GgufValueType ElementType, ulong Count)
{
    public override string ToString() => $"[{ElementType} x {Count}]";
}

public enum GgufValueType : uint
{
    UInt8 = 0, Int8 = 1, UInt16 = 2, Int16 = 3, UInt32 = 4, Int32 = 5, Float32 = 6, Bool = 7,
    String = 8, Array = 9, UInt64 = 10, Int64 = 11, Float64 = 12,
}

/// <summary>One tensor entry from the GGUF header.</summary>
public sealed class GgufTensorInfo
{
    public required string Name { get; init; }
    public required ulong[] Dims { get; init; }
    public required int TypeId { get; init; }
    /// <summary>Offset relative to the start of the tensor data section.</summary>
    public required ulong RelativeOffset { get; init; }
    public GgmlTypeInfo? Type => GgmlTypes.Get(TypeId);
    public string TypeName => GgmlTypes.NameOf(TypeId);

    /// <summary>Element count, or null if it overflows.</summary>
    public ulong? ElementCount
    {
        get
        {
            ulong n = 1;
            foreach (var d in Dims)
            {
                if (d != 0 && n > ulong.MaxValue / d) return null;
                n *= d;
            }
            return n;
        }
    }

    /// <summary>Byte size of the tensor data, or null when the type is unknown or the shape is invalid.</summary>
    public long? ByteSize
    {
        get
        {
            var t = Type;
            var n = ElementCount;
            if (t is null || n is null) return null;
            if (n.Value % (ulong)t.BlockSize != 0) return null;
            var blocks = n.Value / (ulong)t.BlockSize;
            if (blocks > (ulong)(long.MaxValue / t.TypeSize)) return null;
            return (long)blocks * t.TypeSize;
        }
    }
}

/// <summary>Parsed GGUF header (metadata and tensor table). Opening is always read-only.</summary>
public sealed class GgufFile
{
    public const uint Magic = 0x46554747; // "GGUF" little-endian
    public const uint DefaultAlignment = 32;

    public uint Version { get; private set; }
    public ulong TensorCount { get; private set; }
    public ulong MetadataCount { get; private set; }
    public Dictionary<string, object?> Metadata { get; } = new(StringComparer.Ordinal);
    public List<GgufTensorInfo> Tensors { get; } = new();
    public uint Alignment { get; private set; } = DefaultAlignment;
    /// <summary>Absolute file offset where the tensor data section starts.</summary>
    public long DataOffset { get; private set; }
    /// <summary>Absolute file offset where the header (before alignment padding) ends.</summary>
    public long HeaderEnd { get; private set; }
    public long FileLength { get; private set; }
    public List<string> HeaderNotes { get; } = new();

    // Sanity caps so a damaged header cannot make us allocate huge buffers.
    private const ulong MaxStringBytes = 64UL * 1024 * 1024;
    private const ulong MaxTensors = 10_000_000;
    private const ulong MaxKv = 10_000_000;
    private const int MaxDims = 8;

    /// <summary>Opens the file read-only (FileAccess.Read, FileShare.Read) and parses the header.</summary>
    public static GgufFile Read(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        return Read(fs);
    }

    /// <summary>Parses the header from a readable stream positioned at 0.</summary>
    public static GgufFile Read(Stream stream)
    {
        var g = new GgufFile { FileLength = stream.Length };
        var r = new HeaderReader(stream);
        uint magic = r.U32();
        if (magic != Magic)
        {
            if (magic == 0x47475546) throw new GgufFormatException("Big-endian GGUF files are not supported.");
            throw new GgufFormatException("Not a GGUF file (the first 4 bytes are not 'GGUF').");
        }
        g.Version = r.U32();
        if (g.Version == 1) throw new GgufFormatException("GGUF version 1 is too old to check (versions 2 and 3 are supported).");
        if (g.Version > 0xFFFF) throw new GgufFormatException("Big-endian GGUF files are not supported.");
        if (g.Version > 3) g.HeaderNotes.Add($"GGUF version {g.Version} is newer than this tool knows (3); results may be incomplete.");
        g.TensorCount = r.U64();
        g.MetadataCount = r.U64();
        if (g.TensorCount > MaxTensors) throw new GgufFormatException($"Header claims {g.TensorCount} tensors, which is not believable. The header is damaged.");
        if (g.MetadataCount > MaxKv) throw new GgufFormatException($"Header claims {g.MetadataCount} metadata entries, which is not believable. The header is damaged.");

        for (ulong i = 0; i < g.MetadataCount; i++)
        {
            var key = r.Str();
            var type = (GgufValueType)r.U32();
            var value = r.Value(type, depth: 0);
            if (!g.Metadata.TryAdd(key, value)) g.HeaderNotes.Add($"Metadata key '{key}' appears more than once.");
        }

        if (g.Metadata.TryGetValue("general.alignment", out var al))
        {
            uint a = al switch { uint u => u, int s when s > 0 => (uint)s, ulong ul when ul <= uint.MaxValue => (uint)ul, _ => 0 };
            if (a == 0 || (a & (a - 1)) != 0) throw new GgufFormatException($"general.alignment is not a power of two ({al}). The header is damaged.");
            g.Alignment = a;
        }

        for (ulong i = 0; i < g.TensorCount; i++)
        {
            var name = r.Str();
            uint nd = r.U32();
            if (nd == 0 || nd > MaxDims) throw new GgufFormatException($"Tensor '{name}' has {nd} dimensions, which is not valid. The header is damaged.");
            var dims = new ulong[nd];
            for (int d = 0; d < nd; d++) dims[d] = r.U64();
            int typeId = (int)r.U32();
            ulong off = r.U64();
            g.Tensors.Add(new GgufTensorInfo { Name = name, Dims = dims, TypeId = typeId, RelativeOffset = off });
        }

        g.HeaderEnd = r.Position;
        g.DataOffset = AlignUp(g.HeaderEnd, g.Alignment);
        return g;
    }

    public static long AlignUp(long v, long alignment) => (v + alignment - 1) / alignment * alignment;

    private sealed class HeaderReader
    {
        private readonly Stream _s;
        private readonly byte[] _buf = new byte[8];
        public long Position { get; private set; }
        public HeaderReader(Stream s) { _s = s; Position = 0; }

        private void Fill(Span<byte> dst)
        {
            int got = 0;
            while (got < dst.Length)
            {
                int n = _s.Read(dst[got..]);
                if (n <= 0) throw new GgufFormatException("The file ends inside the header. It is truncated (unfinished download?).", truncated: true);
                got += n;
            }
            Position += dst.Length;
        }

        private void Skip(ulong count)
        {
            if (count > (ulong)(_s.Length - Position)) throw new GgufFormatException("The file ends inside the header. It is truncated (unfinished download?).", truncated: true);
            if (_s.CanSeek) { _s.Seek((long)count, SeekOrigin.Current); Position += (long)count; }
            else { var tmp = new byte[4096]; ulong left = count; while (left > 0) { int k = (int)Math.Min(left, 4096UL); Fill(tmp.AsSpan(0, k)); left -= (ulong)k; } }
        }

        public byte U8() { Fill(_buf.AsSpan(0, 1)); return _buf[0]; }
        public ushort U16() { Fill(_buf.AsSpan(0, 2)); return BitConverter.ToUInt16(_buf, 0); }
        public uint U32() { Fill(_buf.AsSpan(0, 4)); return BitConverter.ToUInt32(_buf, 0); }
        public ulong U64() { Fill(_buf.AsSpan(0, 8)); return BitConverter.ToUInt64(_buf, 0); }

        public string Str()
        {
            ulong len = U64();
            if (len > MaxStringBytes) throw new GgufFormatException($"A header string claims {len} bytes, which is not believable. The header is damaged.");
            if (len > (ulong)(_s.Length - Position)) throw new GgufFormatException("The file ends inside the header. It is truncated (unfinished download?).", truncated: true);
            var bytes = new byte[len];
            Fill(bytes);
            return Encoding.UTF8.GetString(bytes);
        }

        private static int FixedSize(GgufValueType t) => t switch
        {
            GgufValueType.UInt8 or GgufValueType.Int8 or GgufValueType.Bool => 1,
            GgufValueType.UInt16 or GgufValueType.Int16 => 2,
            GgufValueType.UInt32 or GgufValueType.Int32 or GgufValueType.Float32 => 4,
            GgufValueType.UInt64 or GgufValueType.Int64 or GgufValueType.Float64 => 8,
            _ => 0,
        };

        public object? Value(GgufValueType type, int depth)
        {
            switch (type)
            {
                case GgufValueType.UInt8: return U8();
                case GgufValueType.Int8: return (sbyte)U8();
                case GgufValueType.UInt16: return U16();
                case GgufValueType.Int16: return (short)U16();
                case GgufValueType.UInt32: return U32();
                case GgufValueType.Int32: return (int)U32();
                case GgufValueType.Float32: return BitConverter.UInt32BitsToSingle(U32());
                case GgufValueType.Bool: return U8() != 0;
                case GgufValueType.String: return Str();
                case GgufValueType.UInt64: return U64();
                case GgufValueType.Int64: return (long)U64();
                case GgufValueType.Float64: return BitConverter.UInt64BitsToDouble(U64());
                case GgufValueType.Array:
                {
                    if (depth > 4) throw new GgufFormatException("Metadata arrays are nested too deeply. The header is damaged.");
                    var et = (GgufValueType)U32();
                    ulong count = U64();
                    if (count > (ulong)_s.Length) throw new GgufFormatException($"A metadata array claims {count} items, which is not believable. The header is damaged.");
                    int fs = FixedSize(et);
                    if (fs > 0)
                    {
                        if (count > ulong.MaxValue / (ulong)fs) throw new GgufFormatException("A metadata array is too large. The header is damaged.");
                        Skip(count * (ulong)fs);
                    }
                    else if (et == GgufValueType.String)
                    {
                        for (ulong i = 0; i < count; i++)
                        {
                            ulong len = U64();
                            if (len > MaxStringBytes) throw new GgufFormatException($"A header string claims {len} bytes, which is not believable. The header is damaged.");
                            Skip(len);
                        }
                    }
                    else if (et == GgufValueType.Array)
                    {
                        for (ulong i = 0; i < count; i++) Value(GgufValueType.Array, depth + 1);
                    }
                    else throw new GgufFormatException($"Unknown metadata array type {(uint)et}. The header is damaged.");
                    return new GgufArraySummary(et, count);
                }
                default:
                    throw new GgufFormatException($"Unknown metadata value type {(uint)type}. The header is damaged.");
            }
        }
    }
}
