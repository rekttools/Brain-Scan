using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrainScan.Core;

/// <summary>
/// Binary safety & export-defect helpers for GGUF files and non-GGUF model files:
/// - Trailing / appended polyglot & steganography payload detection after the last tensor
/// - Non-GGUF format identification (PyTorch Pickle RCE opcode scan, Safetensors header validation, disguised executables)
/// - Lookup-table export-defect checks (catches SelfForge-style rounded/degenerate rope_freqs / rope_factors tables)
/// </summary>
internal static class BinarySafety
{
    private static readonly Regex TrailingTextThreat = new(
        @"(?i)(?:\bcmd(?:\.exe)?\s*/[ck]\b|\bpowershell(?:\.exe)?\b|\bInvoke-Expression\b|\bcurl\s+https?://|\bwget\s+https?://|#!/bin/(?:ba)?sh)",
        RegexOptions.CultureInvariant);

    private static readonly string[] DangerousPickleModules =
    {
        "os\n", "posix\n", "nt\n", "subprocess", "builtins", "__builtin__",
        "eval", "exec", "system", "popen", "commands", "webbrowser", "socket",
        "urllib", "requests", "http.client", "shutil", "importlib", "__import__",
    };

    /// <summary>
    /// Inspects up to 65,536 bytes of extra data appended after the last aligned tensor.
    /// Returns a description if a polyglot executable, archive, pickle, script, or command payload is found; null otherwise.
    /// </summary>
    public static string? InspectTrailingBytes(string path, long offset, long extraLength, bool entire = false)
    {
        if (extraLength <= 0 || offset < 0) return null;
        const int windowSize = 65536;
        long maxZeroScan = entire ? extraLength : 64L * 1024 * 1024;
        var buf = new byte[windowSize];
        try
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long pos = offset;
            long endLimit = offset + Math.Min(extraLength, maxZeroScan);
            long firstNonZero = -1;
            while (pos < endLimit)
            {
                int chunk = (int)Math.Min(windowSize, endLimit - pos);
                int n = RandomAccess.Read(h, buf.AsSpan(0, chunk), pos);
                if (n <= 0) break;
                int nz = buf.AsSpan(0, n).IndexOfAnyExcept((byte)0);
                if (nz >= 0) { firstNonZero = pos + nz; break; }
                pos += n;
            }
            if (firstNonZero < 0) return null;
            long payloadEnd = offset + extraLength;
            long cursor = firstNonZero;
            if (!entire)
            {
                long remaining = payloadEnd - firstNonZero;
                int toRead = (int)Math.Min(remaining, windowSize);
                int got = ReadPayload(h, buf, cursor, toRead);
                if (got < 2) return null;
                return DescribePayload(buf.AsSpan(0, got));
            }
            while (cursor < payloadEnd)
            {
                int toRead = (int)Math.Min(windowSize, payloadEnd - cursor);
                int got = ReadPayload(h, buf, cursor, toRead);
                if (got < 2) return null;
                var hit = DescribePayload(buf.AsSpan(0, got));
                if (hit is not null) return hit;
                cursor += got;
            }
        }
        catch { /* read errors are already handled by the main scanner */ }
        return null;
    }

    private static int ReadPayload(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte[] buf, long offset, int toRead)
    {
        int got = 0;
        while (got < toRead)
        {
            int n = RandomAccess.Read(h, buf.AsSpan(got, toRead - got), offset + got);
            if (n <= 0) break;
            got += n;
        }
        return got;
    }

    private static string? DescribePayload(ReadOnlySpan<byte> payload)
    {
        if (payload.Length >= 2 && payload[0] == (byte)'M' && payload[1] == (byte)'Z')
            return "a Windows PE executable header (MZ) appended after the model weights";
        if (payload.Length >= 4 && payload[0] == 0x7F && payload[1] == (byte)'E' && payload[2] == (byte)'L' && payload[3] == (byte)'F')
            return "a Linux ELF executable header appended after the model weights";
        if (payload.Length >= 4 && ((payload[0] == 0xFE && payload[1] == 0xED && payload[2] == 0xFA && payload[3] is 0xCE or 0xCF) ||
                                    (payload[0] is 0xCE or 0xCF && payload[1] == 0xFA && payload[2] == 0xED && payload[3] == 0xFE)))
            return "a macOS Mach-O executable header appended after the model weights";
        if (payload.Length >= 4 && payload[0] == (byte)'P' && payload[1] == (byte)'K' && payload[2] == 0x03 && payload[3] == 0x04)
            return "a ZIP archive (PK..) appended after the model weights (possible polyglot file)";
        if (payload.Length >= 2 && payload[0] == 0x1F && payload[1] == 0x8B)
            return "a GZIP archive appended after the model weights";
        if (payload.Length >= 6 && payload[0] == 0x37 && payload[1] == 0x7A && payload[2] == 0xBC && payload[3] == 0xAF && payload[4] == 0x27 && payload[5] == 0x1C)
            return "a 7-Zip archive appended after the model weights";
        if (payload.Length >= 4 && payload[0] == (byte)'%' && payload[1] == (byte)'P' && payload[2] == (byte)'D' && payload[3] == (byte)'F')
            return "a PDF document appended after the model weights (polyglot)";
        if (payload.Length >= 2 && payload[0] == (byte)'#' && payload[1] == (byte)'!')
            return "a script shebang (#!) appended after the model weights";
        if (payload.Length >= 3 && payload[0] == 0x80 && payload[1] is >= 2 and <= 5)
            return "a Python pickle stream appended after the model weights";

        var ascii = Encoding.ASCII.GetString(payload);
        var m = TrailingTextThreat.Match(ascii);
        if (m.Success)
            return "an embedded shell or download command (" + m.Value.Trim() + ") appended after the model weights";
        return null;
    }

    /// <summary>
    /// When a file does not start with 'GGUF', identifies whether it is a PyTorch/Pickle file (and scans for RCE globals),
    /// a Safetensors file (and validates its JSON header), or a disguised executable/script.
    /// </summary>
    public static (string Code, string Message)? InspectNonGgufFile(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            // Stream length follows symlinks; FileInfo.Length on Linux reports the symlink text length.
            long fileLength = HealthScanner.ModelFileLength(path);
            if (!fi.Exists || fileLength < 4) return null;
            int headLen = (int)Math.Min(fileLength, 4096);
            var head = new byte[headLen];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                int got = fs.Read(head, 0, headLen);
                if (got < 4) return null;
            }

            // 1. Disguised executable or script
            if (head[0] == (byte)'M' && head[1] == (byte)'Z')
                return ("disguised-executable", "Not a GGUF file: this is a Windows executable (PE/MZ) disguised as a model file. Do not run it.");
            if (head[0] == 0x7F && head[1] == (byte)'E' && head[2] == (byte)'L' && head[3] == (byte)'F')
                return ("disguised-executable", "Not a GGUF file: this is a Linux ELF executable disguised as a model file. Do not run it.");
            if (head[0] == (byte)'#' && head[1] == (byte)'!')
                return ("disguised-executable", "Not a GGUF file: this is a script (#!) rather than a model file.");

            // 2. Raw Python Pickle (protocol 2..5: 0x80 0x02..0x05)
            if (head[0] == 0x80 && head[1] is >= 2 and <= 5)
            {
                var hit = FindDangerousPickleGlobal(head) ?? ScanPickleBytes(path);
                if (hit is not null)
                    return ("pickle-unsafe", "Not a GGUF file: this is a Python Pickle file containing dangerous code-execution references (" + hit + "). Pickle files can run arbitrary code when loaded.");
                return ("pickle-format", "Not a GGUF file: this is a Python Pickle file. Pickle files can execute arbitrary code on load; prefer GGUF or Safetensors.");
            }

            // 3. ZIP archive (PyTorch .pt/.pth/.bin often wraps data.pkl in a ZIP)
            if (head[0] == (byte)'P' && head[1] == (byte)'K' && head[2] == 0x03 && head[3] == 0x04)
            {
                var zipHit = ScanZipForPickle(path, out bool hasPickle);
                if (zipHit is not null)
                    return ("pickle-unsafe", "Not a GGUF file: this is a PyTorch/ZIP archive containing a Pickle file with dangerous code-execution references (" + zipHit + "). Do not load it.");
                if (hasPickle)
                    return ("pickle-format", "Not a GGUF file: this is a PyTorch ZIP/Pickle archive. Pickle files can run arbitrary code on load; prefer GGUF or Safetensors.");
            }

            // 4. Safetensors (8-byte little-endian header size followed by JSON object '{')
            if (fileLength >= 10)
            {
                ulong stLen = BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(0, 8));
                if (stLen >= 2 && stLen <= 100UL * 1024 * 1024 && (long)stLen + 8 <= fileLength && head[8] == (byte)'{')
                {
                    int readJson = (int)Math.Min((long)stLen, 2 * 1024 * 1024);
                    var jbuf = new byte[readJson];
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    fs.Seek(8, SeekOrigin.Begin);
                    int got = fs.Read(jbuf, 0, readJson);
                    if ((long)stLen <= readJson && got == readJson)
                    {
                        try
                        {
                            using var doc = JsonDocument.Parse(jbuf);
                            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                                return ("safetensors-format", "Not a GGUF file: this is a Safetensors file (JSON header valid, " + stLen + " bytes). Brain Scan's full tensor check is for GGUF files.");
                        }
                        catch (JsonException)
                        {
                            return ("safetensors-corrupt", "Not a GGUF file: looks like a Safetensors file, but its JSON header is malformed/damaged.");
                        }
                    }
                    return ("safetensors-format", "Not a GGUF file: this is a Safetensors file (header " + stLen + " bytes). Brain Scan's full tensor check is for GGUF files.");
                }
            }
        }
        catch { /* fall back to standard non-GGUF error */ }
        return null;
    }

    private static string? ScanPickleBytes(string path)
    {
        try
        {
            long len = Math.Min(HealthScanner.ModelFileLength(path), 256 * 1024);
            var buf = new byte[len];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            int got = fs.Read(buf, 0, (int)len);
            return FindDangerousPickleGlobal(buf.AsSpan(0, got));
        }
        catch { return null; }
    }

    private static string? ScanZipForPickle(string path, out bool hasPickle)
    {
        hasPickle = false;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            foreach (var entry in zip.Entries)
            {
                if (!entry.FullName.EndsWith(".pkl", StringComparison.OrdinalIgnoreCase) &&
                    !entry.FullName.EndsWith("pickle", StringComparison.OrdinalIgnoreCase))
                    continue;
                hasPickle = true;
                int toRead = (int)Math.Min(entry.Length, 256 * 1024);
                var buf = new byte[toRead];
                using var s = entry.Open();
                int got = 0;
                while (got < toRead)
                {
                    int n = s.Read(buf, got, toRead - got);
                    if (n <= 0) break;
                    got += n;
                }
                var hit = FindDangerousPickleGlobal(buf.AsSpan(0, got));
                if (hit is not null) return entry.FullName + ": " + hit;
            }
        }
        catch { }
        return null;
    }

    private static string? FindDangerousPickleGlobal(ReadOnlySpan<byte> data)
    {
        // Check for REDUCE (0x52), GLOBAL (0x63 'c'), STACK_GLOBAL (0x93), INST (0x69 'i'), OBJ (0x6F 'o')
        bool hasExecOp = false; foreach (byte op in data) { if (op is 0x52 or 0x63 or 0x93 or 0x69 or 0x6F) { hasExecOp = true; break; } }
        if (!hasExecOp) return null;
        string text = Encoding.Latin1.GetString(data);
        foreach (var mod in DangerousPickleModules)
        {
            if (text.Contains(mod, StringComparison.Ordinal))
                return mod.Trim();
        }
        return null;
    }

    /// <summary>
    /// Reads a small 1D float lookup-table tensor (e.g. rope_freqs.weight, rope_factors_long/short)
    /// and checks for SelfForge-style export defects: non-positive values, degenerate constant values,
    /// or float lookup tables rounded off to integers.
    /// Returns an error message if a defect is found, or null if healthy/unreadable.
    /// </summary>
    public readonly record struct LookupTableCheckResult(string? Defect, string? Note, bool ReadError);

    public static string? InspectLookupTable(string path, TensorReport tr) => InspectLookupTableDetailed(path, tr).Defect;

    public static LookupTableCheckResult InspectLookupTableDetailed(string path, TensorReport tr)
    {
        if (tr.Missing || tr.Bytes is null || tr.Bytes <= 0)
            return new(null, tr.Name + " lookup table was not checked (missing or empty tensor data).", true);
        if (tr.Bytes > 256 * 1024)
            return new(null, tr.Name + " lookup table was not checked (exceeds the inspection limit of " + Fmt.ExactBytes(256L * 1024) + ").", false);
        long? elemCount = MetaNumbers.Elements(tr.Dims);
        if (elemCount is null || elemCount < 4 || elemCount > 16384)
            return new(null, tr.Name + " lookup table was not checked (element count outside 4..16384).", false);
        int n = (int)elemCount.Value;
        int elemSize = tr.Type switch
        {
            "F32" => 4,
            "F16" or "BF16" => 2,
            _ => 0,
        };
        if (elemSize == 0)
            return new(null, tr.Name + " lookup table was not checked (unsupported type " + tr.Type + ").", false);
        if (tr.Bytes.Value < (long)n * elemSize)
            return new(null, tr.Name + " lookup table was not checked (declared byte size smaller than element count).", true);

        try
        {
            var raw = new byte[n * elemSize];
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            int got = 0;
            while (got < raw.Length)
            {
                int r = RandomAccess.Read(h, raw.AsSpan(got), tr.Offset + got);
                if (r <= 0) return new(null, tr.Name + " lookup table could not be read (truncated data).", true);
                got += r;
            }

            var vals = new float[n];
            for (int i = 0; i < n; i++)
            {
                vals[i] = tr.Type switch
                {
                    "F32" => BitConverter.ToSingle(raw, i * 4),
                    "F16" => (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(i * 2, 2))),
                    "BF16" => BitConverter.UInt32BitsToSingle((uint)BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(i * 2, 2)) << 16),
                    _ => 0f,
                };
            }

            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            int nonPositive = 0, exactInt = 0;
            var distinct = new HashSet<int>();
            foreach (var v in vals)
            {
                if (!float.IsFinite(v)) return new(tr.Name + " contains NaN or infinite lookup-table values.", null, false);
                if (v <= 0f) nonPositive++;
                if (v < min) min = v;
                if (v > max) max = v;
                if (MathF.Abs(v - MathF.Round(v)) < 1e-4f) exactInt++;
                if (distinct.Count < 16) distinct.Add(BitConverter.SingleToInt32Bits(v));
            }

            if (nonPositive > 0)
                return new(tr.Name + " has " + nonPositive + " zero or negative value(s) (min " + min.ToString("G4") + "). Lookup tables for RoPE frequencies/factors must be positive.", null, false);

            if (n >= 8 && distinct.Count <= 2)
                return new(tr.Name + " is degenerate/constant (only " + distinct.Count + " unique value(s) across " + n + " entries). This indicates a broken export.", null, false);

            // SelfForge-style export defect: a float RoPE lookup table whose fractional values were rounded off to integers
            if (n >= 8 && (max - min) >= 0.5f && exactInt == n)
                return new(tr.Name + " has all " + n + " float entries rounded to exact integers (range " + min.ToString("G4") + ".." + max.ToString("G4") + "). This matches a rounded-lookup-table export defect (like the SelfForge bug) and degrades quality.", null, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(null, tr.Name + " lookup table could not be read: " + ex.Message, true);
        }
        return new(null, null, false);
    }
}
