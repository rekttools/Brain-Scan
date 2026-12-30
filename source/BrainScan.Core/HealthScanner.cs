using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace BrainScan.Core;

/// <summary>
/// Read-only GGUF health scanner. Model files are opened with FileAccess.Read and FileShare.Read
/// and are never written, moved or deleted.
/// </summary>
public static class HealthScanner
{
    private const int ChunkBytes = 1 << 20;
    private static readonly Regex BlockTensor = new(@"(?:^|\.)blk\.(\d+)\.", RegexOptions.CultureInvariant);

    // Byte offsets of half-precision scale fields inside one block, first entry = main scale "d".
    private static readonly Dictionary<int, int[]> ScaleOffsets = new()
    {
        [GgmlTypes.Q4_0] = new[] { 0 }, [GgmlTypes.Q4_1] = new[] { 0, 2 }, [GgmlTypes.Q5_0] = new[] { 0 },
        [GgmlTypes.Q5_1] = new[] { 0, 2 }, [GgmlTypes.Q8_0] = new[] { 0 }, [GgmlTypes.Q8_1] = new[] { 0 },
        [GgmlTypes.Q2_K] = new[] { 80, 82 }, [GgmlTypes.Q3_K] = new[] { 108 }, [GgmlTypes.Q4_K] = new[] { 0, 2 },
        [GgmlTypes.Q5_K] = new[] { 0, 2 }, [GgmlTypes.Q6_K] = new[] { 208 },
        [GgmlTypes.IQ2_XXS] = new[] { 0 }, [GgmlTypes.IQ2_XS] = new[] { 0 }, [GgmlTypes.IQ3_XXS] = new[] { 0 },
        [GgmlTypes.IQ1_S] = new[] { 0 }, [GgmlTypes.IQ4_NL] = new[] { 0 }, [GgmlTypes.IQ3_S] = new[] { 0 },
        [GgmlTypes.IQ2_S] = new[] { 0 }, [GgmlTypes.IQ4_XS] = new[] { 0 },
        [GgmlTypes.TQ1_0] = new[] { 52 }, [GgmlTypes.TQ2_0] = new[] { 64 },
    };

    private static readonly Regex OllamaBlob = new("^sha256[-:](?<h>[0-9a-fA-F]{64})$", RegexOptions.CultureInvariant);

    /// <summary>True if the file starts with the GGUF magic. Opens read-only.</summary>
    public static bool LooksLikeGguf(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16);
            Span<byte> b = stackalloc byte[4];
            return fs.Read(b) == 4 && b[0] == (byte)'G' && b[1] == (byte)'G' && b[2] == (byte)'U' && b[3] == (byte)'F';
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Scans one model file (and its sibling shards when it is part of a split set).</summary>
    public static ModelReport Scan(string path, ScanOptions? options = null, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        options ??= new ScanOptions();
        var sw = Stopwatch.StartNew();
        bool explicitParts = options.Parts is { Count: > 0 };
        var full = Path.GetFullPath(path);
        if (!explicitParts && !File.Exists(full)) throw new FileNotFoundException("File not found.", full);

        var planned = new List<(string Path, string? From)>();
        SplitSet.SplitName? split = null;
        if (explicitParts)
        {
            foreach (var part in options.Parts!)
            {
                var fp = Path.GetFullPath(part.Path);
                if (!File.Exists(fp)) throw new FileNotFoundException("File not found.", fp);
                planned.Add((fp, part.FromName));
                if (split is null && !string.IsNullOrEmpty(part.FromName))
                    split = SplitSet.Parse(Path.GetFileName(part.FromName));
            }
            if (!File.Exists(full)) full = planned[0].Path;
        }
        else
        {
            split = options.FollowSplits ? SplitSet.Parse(Path.GetFileName(full)) : null;
            if (split is not null)
            {
                foreach (var shard in SplitSet.ExpectedShards(full))
                    if (File.Exists(shard)) planned.Add((shard, null));
            }
            else planned.Add((full, null));
        }

        long? peekedCount = null;
        if (!explicitParts && split is null && options.FollowSplits && planned.Count == 1)
        {
            try
            {
                var peek = GgufFile.Read(planned[0].Path);
                if (peek.Metadata.TryGetValue("split.count", out var raw) && AsLong(raw) is long n && n > 1)
                    peekedCount = n;
            }
            catch (Exception ex) when (ex is GgufFormatException or IOException or UnauthorizedAccessException) { }
        }

        bool thorough = explicitParts
            ? planned.Count > 1 || (split?.Count ?? 1) > 1
            : (split is not null && split.Count > 1) || peekedCount is > 1;
        var mode = ScanMode.Full;
        var report = new ModelReport { Path = full, Mode = mode };
        // An Ollama blob (sha256-HEX in a blobs folder) is named from the manifests next to it.
        var blobNames = (options.NameIndex ?? new OllamaNameIndex()).Lookup(full);
        if (blobNames is not null) report.SetOllamaNames(blobNames);

        if (!explicitParts && split is not null)
        {
            foreach (var missing in SplitSet.ExpectedShards(full).Where(p => !File.Exists(p)))
                report.Add(Severity.Bad, "split-missing", $"Part {Path.GetFileName(missing)} of this {split.Count}-part model is missing. The model cannot load without every part.");
            report.Info["parts"] = split.Count.ToString(CultureInfo.InvariantCulture);
        }
        else if (thorough)
            report.Info["parts"] = (peekedCount ?? split?.Count ?? planned.Count).ToString(CultureInfo.InvariantCulture);

        long filesTotal = 0;
        foreach (var item in planned) filesTotal += ModelFileLength(item.Path);

        bool savedHash = options.HashFiles;
        bool savedEntire = options.ReadEntire;
        var savedMeter = options.Meter;
        var headers = new List<(string Path, string? From, GgufFile? Header)>();
        try
        {
            if (thorough)
                options.HashFiles = true;
            // One meter for the whole model so tensor progress cannot mix with hashing.
            if (thorough || progress is not null)
                options.Meter = new CoverageMeter(filesTotal);
            options.ReadEntire = true;
            for (int i = 0; i < planned.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var g = ScanFile(planned[i].Path, planned[i].From, report, options, progress, ct);
                headers.Add((planned[i].Path, planned[i].From, g));
            }
            // Headers are not tensor data, so the running total stops short of the file size.
            // Close the tensor phase at 100% before any hashing line is printed.
            if (progress is not null && filesTotal > 0)
                ReportPhaseComplete(progress, "tensors", filesTotal);
            if (options.HashFiles || options.ExpectedSha256 is not null)
            {
                int fileCount = report.Files.Count;
                for (int i = 0; i < fileCount; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var fr = report.Files[i];
                    HashWholeFile(fr.Path, fr, report, options, progress, ct);
                }
                if (progress is not null && filesTotal > 0)
                    ReportPhaseComplete(progress, "hash", filesTotal);
            }
        }
        finally
        {
            options.HashFiles = savedHash;
            options.ReadEntire = savedEntire;
            options.Meter = savedMeter;
        }

        if (report.Tensors.Count == 0)
        {
            foreach (var fr in report.Files)
                if (fr.HeaderOk && fr.TensorCount == 0)
                    report.Add(Severity.Warning, "no-tensors", "This file has no weights in it (vocab-only or damaged).", file: Path.GetFileName(fr.Path));
        }

        if (split is not null || peekedCount is not null || (explicitParts && thorough))
            CheckSplitSet(report, headers, split);
        if (headers.Count > 1) MergeMetadata(report, headers);
        if (thorough) InspectPartText(report, headers);
        CheckDuplicates(report);
        TensorFindings(report, options);
        LabelCheck(report, headers.FirstOrDefault(h => h.Header is not null).Header, split?.Stem ?? Path.GetFileNameWithoutExtension(full));
        if (thorough) WriteSplitSummary(report);
        Coverage(report);

        if (options.HashTensors && report.Tensors.All(t => t.Sha256 is not null))
            report.ContentRoot = ContentRoot(report.Tensors);

        report.Elapsed = sw.Elapsed;
        return report;
    }

    /// <summary>Order-independent hash over every tensor's name and SHA-256.</summary>
    public static string ContentRoot(IEnumerable<TensorReport> tensors)
    {
        var sb = new StringBuilder();
        foreach (var t in tensors.OrderBy(t => t.Name, StringComparer.Ordinal))
            sb.Append(t.Name).Append('\0').Append(t.Sha256).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    /// <summary>
    /// Size of the model file itself. On Linux a Hugging Face Hub cache entry is a symlink, and
    /// FileInfo.Length reports the length of the link text instead of the target file, so the size is
    /// read from an opened stream (fstat), which follows the link. Falls back to the resolved link target.
    /// </summary>
    internal static long ModelFileLength(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return fs.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                var target = File.ResolveLinkTarget(path, returnFinalTarget: true);
                if (target is not null) return new FileInfo(target.FullName).Length;
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
            return new FileInfo(path).Length;
        }
    }

    private static GgufFile? ScanFile(string path, string? fromName, ModelReport report, ScanOptions o, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var name = Path.GetFileName(path);
        long length = ModelFileLength(path);
        var fr = new FileReport { Path = path, Length = length, SourceName = string.IsNullOrWhiteSpace(fromName) ? null : fromName };
        report.Files.Add(fr);

        GgufFile g;
        try
        {
            g = GgufFile.Read(path);
        }
        catch (GgufFormatException ex)
        {
            var nonGguf = ex.Message.StartsWith("Not a GGUF file", StringComparison.Ordinal) ? BinarySafety.InspectNonGgufFile(path) : null;
            if (nonGguf is not null) report.Add(Severity.Bad, nonGguf.Value.Code, nonGguf.Value.Message, file: name);
            else report.Add(Severity.Bad, ex.Truncated ? "truncated-header" : "header", ex.Message, file: name);
            return null;
        }
        fr.HeaderOk = true;
        fr.Version = g.Version;
        fr.TensorCount = g.Tensors.Count;
        fr.DataOffset = g.DataOffset;
        fr.Alignment = g.Alignment;
        foreach (var n in g.HeaderNotes) report.Add(Severity.Warning, "header-note", n, file: name);
        foreach (var k in g.DuplicateMetadataKeys.Distinct(StringComparer.Ordinal))
            report.Add(Severity.Bad, "duplicate-metadata", $"Metadata key '{k}' appears more than once. Duplicate keys can cause parser confusion between loaders.", file: name);
        foreach (var k in g.NullByteMetadataKeys.Distinct(StringComparer.Ordinal))
            report.Add(Severity.Bad, "null-byte-metadata", $"Metadata entry '{k}' contains a null byte (\\0), which can truncate C strings in native loaders.", file: name);
        foreach (var k in g.ControlCharMetadataKeys.Distinct(StringComparer.Ordinal))
            report.Add(Severity.Warning, "control-char-metadata", $"Metadata entry '{k}' contains unexpected control characters.", file: name);
        foreach (var k in g.NullByteTensorNames.Distinct(StringComparer.Ordinal))
            report.Add(Severity.Bad, "null-byte-tensor", $"Tensor name '{k}' contains a null byte (\\0), which can truncate C strings in native loaders.", file: name);
        foreach (var k in g.ControlCharTensorNames.Distinct(StringComparer.Ordinal))
            report.Add(Severity.Warning, "control-char-tensor", $"Tensor name '{k}' contains unexpected control or hidden characters.", file: name);
        foreach (var k in g.OversizedMetadataKeys.Distinct(StringComparer.Ordinal))
            report.Add(Severity.Warning, "oversized-metadata", $"Metadata entry '{k}' is unusually large (possible parser DoS or hidden data).", file: name);

        // ---- Structural checks ----
        var placed = new List<(GgufTensorInfo T, long Start, long End)>();
        long missingTensors = 0, missingBytes = 0; string? firstMissing = null;
        var scanList = new List<(GgufTensorInfo T, long Start, TensorReport R)>();
        foreach (var t in g.Tensors)
        {
            long? size = t.ByteSize;
            long start = (long)Math.Min(t.RelativeOffset, (ulong)(long.MaxValue / 2)) + g.DataOffset;
            var tr = new TensorReport
            {
                Name = t.Name, Type = t.TypeName, Dims = t.Dims, File = name, Offset = start, Bytes = size,
                Depth = t.Type?.Depth ?? CheckDepth.NotChecked,
            };
            report.Tensors.Add(tr);

            if (t.Type is null)
            {
                report.Add(Severity.Warning, "unknown-type", $"Uses tensor type id {t.TypeId}, which this tool does not know, so its size and layout cannot be checked.", t.Name, name);
                tr.Missing = true;
                continue;
            }
            if (size is null)
            {
                report.Add(Severity.Bad, "bad-shape", $"Its shape [{string.Join(", ", t.Dims)}] does not fit {t.TypeName} blocks of {t.Type.BlockSize}. The header is damaged.", t.Name, name);
                tr.Missing = true;
                continue;
            }
            if (t.RelativeOffset % g.Alignment != 0)
                report.Add(Severity.Bad, "misaligned", $"Its data offset is not a multiple of the file's {g.Alignment}-byte alignment. Loaders will reject or misread it.", t.Name, name);

            if (t.RelativeOffset > (ulong)long.MaxValue - (ulong)g.DataOffset || size.Value > long.MaxValue - start)
            {
                report.Add(Severity.Bad, "offset-overflow", "Its data offset or size overflows 64-bit bounds. The header is damaged or crafted.", t.Name, name);
                tr.Missing = true;
                continue;
            }
            long end = start + size.Value;
            placed.Add((t, start, end));
            if (end > length)
            {
                missingTensors++;
                missingBytes = Math.Max(missingBytes, end - length);
                firstMissing ??= t.Name;
                tr.Missing = true;
                continue;
            }
            scanList.Add((t, start, tr));
        }

        if (missingTensors > 0)
            report.Add(Severity.Bad, "truncated", $"The file is cut short: {missingTensors} tensor(s) (first: {firstMissing}) run past the end of the file, at least {Fmt.Bytes(missingBytes)} is missing. Re-download it.", file: name);

        placed.Sort((a, b) => a.Start.CompareTo(b.Start));
        for (int i = 1; i < placed.Count; i++)
        {
            if (placed[i].Start < placed[i - 1].End)
                report.Add(Severity.Bad, "overlap", $"Its data overlaps tensor {placed[i - 1].T.Name}. The header is damaged.", placed[i].T.Name, name);
        }
        if (placed.Count > 0 && missingTensors == 0)
        {
            long lastEnd = placed.Max(p => p.End);
            long alignedEnd = GgufFile.AlignUp(lastEnd, g.Alignment);
            long extra = length - alignedEnd;
            if (extra > 0)
            {
                var threat = BinarySafety.InspectTrailingBytes(path, alignedEnd, extra, o.ReadEntire);
                if (threat is not null) report.Add(Severity.Bad, "trailing-payload", $"Suspicious appended data ({Fmt.Bytes(extra)}) after the last tensor: found {threat}.", file: name);
                else report.Add(Severity.Warning, "extra-bytes", $"There are {Fmt.Bytes(extra)} of extra data after the last tensor. The file may have been joined or written wrong.", file: name);
            }
        }

        // ---- Tail of zeros (pre-sized file from an unfinished download) ----
        if (g.DataOffset < length)
        {
            long zeroCap = o.ReadEntire ? long.MaxValue / 4 : Math.Max(o.TailZeroBadBytes * 2, 64L << 20);
            fr.TrailingZeroBytes = TrailingZeros(path, g.DataOffset, length, zeroCap, ct);
            if (fr.TrailingZeroBytes >= o.TailZeroBadBytes)
                report.Add(Severity.Bad, "zero-tail", $"The last {Fmt.Bytes(fr.TrailingZeroBytes)}{(fr.TrailingZeroBytes >= zeroCap ? "+" : "")} of the file are all zeros. This usually means the download stopped early but the file was already full size. Re-download it.", file: name);
            else if (fr.TrailingZeroBytes >= o.TailZeroWarnBytes)
                report.Add(Severity.Warning, "zero-tail", $"The last {Fmt.Bytes(fr.TrailingZeroBytes)} of the file are all zeros. That can be normal padding, but it can also mean an unfinished download.", file: name);
        }

        // ---- Tensor data ----
        int done = 0;
        long bytesRead = 0;
        var ranges = new ReadRanges();
        using (var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess))
        {
            var po = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, o.MaxParallelism), CancellationToken = ct };
            Parallel.ForEach(scanList, po, item =>
            {
                ScanTensor(h, item.Start, item.T, item.R, o, ct, n =>
                {
                    Interlocked.Add(ref bytesRead, n);
                    o.Meter?.AddTensor(n);
                }, ranges);
                int d = Interlocked.Increment(ref done);
                var meter = o.Meter;
                progress?.Report(new ScanProgress(name, d, scanList.Count, Interlocked.Read(ref bytesRead), "tensors", 0, meter?.TensorShown ?? 0, meter?.FilesTotal ?? 0));
            });
        }
        // Overlapping tensors (a damaged header) read the same bytes twice; count each file byte once.
        report.BytesRead += ranges.UnionLength();
        return g;
    }

    /// <summary>Marks a finished phase at 100% of the real size of every part.</summary>
    private static void ReportPhaseComplete(IProgress<ScanProgress> progress, string stage, long filesTotal)
    {
        long total = filesTotal < 0 ? 0 : filesTotal;
        progress.Report(new ScanProgress("", 0, 0, total, stage, total, total, total));
    }

    private static void HashWholeFile(string path, FileReport fr, ModelReport report, ScanOptions o, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        using var ih = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[4 << 20];
        int n;
        long total = fs.Length;
        long hashed = 0;
        string hashName = Path.GetFileName(path);
        var meter = o.Meter;
        if (meter is not null)
            progress?.Report(new ScanProgress(hashName, 0, 0, 0, "hash", total, meter.HashShown, meter.FilesTotal));
        else
            progress?.Report(new ScanProgress(hashName, 0, 0, 0, "hash", total));
        while ((n = fs.Read(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            ih.AppendData(buf, 0, n);
            report.BytesHashed += n;
            hashed += n;
            meter?.AddHashed(n);
            if (meter is not null)
                progress?.Report(new ScanProgress(hashName, 0, 0, hashed, "hash", total, meter.HashShown, meter.FilesTotal));
            else
                progress?.Report(new ScanProgress(hashName, 0, 0, hashed, "hash", total));
        }
        fr.Sha256 = Convert.ToHexString(ih.GetHashAndReset()).ToLowerInvariant();

        string? expected = o.ExpectedSha256;
        string source = "the expected hash you gave";
        var m = OllamaBlob.Match(Path.GetFileName(path));
        if (expected is null && m.Success) { expected = m.Groups["h"].Value; source = "the hash in its file name"; }
        if (expected is null) return;
        if (string.Equals(expected.Trim(), fr.Sha256, StringComparison.OrdinalIgnoreCase))
            report.Add(Severity.Info, "sha256-match", $"SHA-256 matches {source}.", file: Path.GetFileName(path));
        else
            report.Add(Severity.Bad, "sha256-mismatch", $"SHA-256 does not match {source}. The file is not the one it should be (damaged or swapped).", file: Path.GetFileName(path));
    }

    private static long TrailingZeros(string path, long dataStart, long length, long cap, CancellationToken ct)
    {
        using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        var buf = new byte[ChunkBytes];
        long zeros = 0, pos = length;
        while (pos > dataStart && zeros < cap)
        {
            ct.ThrowIfCancellationRequested();
            int len = (int)Math.Min(buf.Length, pos - dataStart);
            pos -= len;
            var span = buf.AsSpan(0, len);
            ReadExact(h, span, pos);
            int last = span.LastIndexOfAnyExcept((byte)0);
            if (last >= 0) return zeros + (len - 1 - last);
            zeros += len;
        }
        return zeros;
    }

    private static int ReadExact(SafeFileHandle h, Span<byte> dst, long offset)
    {
        int got = 0;
        while (got < dst.Length)
        {
            int n = RandomAccess.Read(h, dst[got..], offset + got);
            if (n <= 0) break;
            got += n;
        }
        return got;
    }

    private static void ScanTensor(SafeFileHandle h, long absStart, GgufTensorInfo ti, TensorReport tr, ScanOptions o, CancellationToken ct, Action<long> addBytes, ReadRanges ranges)
    {
        var t = ti.Type!;
        long size = ti.ByteSize!.Value;
        int blockBytes = t.TypeSize;
        int groupBlocks = t.BlockSize == 1 ? 256 : 1;
        int groupBytes = blockBytes * groupBlocks;
        var windows = new List<(long Off, long Len)> { (0, size) };

        long elemsPlanned = windows.Sum(w => w.Len) / blockBytes * t.BlockSize;
        long blocksPlanned = windows.Sum(w => w.Len) / blockBytes;
        long stride = Math.Max(1, elemsPlanned / Math.Max(1, o.SampleTarget));
        long scaleStride = Math.Max(1, blocksPlanned / Math.Max(1, o.SampleTarget));
        var sample = new float[Math.Min(elemsPlanned, (long)o.SampleTarget + 1)];
        int sampleN = 0;
        var scaleSample = new float[Math.Min(blocksPlanned, (long)o.SampleTarget + 1)];
        int scaleN = 0;
        float scaleMax = 0;

        ScaleOffsets.TryGetValue(ti.TypeId, out var scaleOffs);
        bool decode = t.Depth == CheckDepth.Values;
        using var ih = o.HashTensors ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;

        int chunk = Math.Max(groupBytes, ChunkBytes / groupBytes * groupBytes);
        var buf = new byte[chunk];
        var vals = decode ? new float[chunk / blockBytes * t.BlockSize] : Array.Empty<float>();
        long elemIdx = 0, blockIdx = 0;
        double maxAbs = 0;

        foreach (var (off, len) in windows)
        {
            long done = 0;
            while (done < len)
            {
                ct.ThrowIfCancellationRequested();
                int want = (int)Math.Min(chunk, len - done);
                var span = buf.AsSpan(0, want);
                int got = ReadExact(h, span, absStart + off + done);
                addBytes(got);
                ranges.Add(absStart + off + done, got);
                tr.BytesRead += got;
                if (got < want) { tr.Missing = true; return; }
                ih?.AppendData(span);

                for (int gofs = 0; gofs < want; gofs += groupBytes)
                {
                    var g = span.Slice(gofs, Math.Min(groupBytes, want - gofs));
                    tr.BlocksChecked++;
                    if (g.IndexOfAnyExcept((byte)0) < 0) tr.ZeroBlocks++;
                }

                int blocks = want / blockBytes;
                if (scaleOffs is not null)
                {
                    for (int b = 0; b < blocks; b++, blockIdx++)
                    {
                        var blk = span.Slice(b * blockBytes, blockBytes);
                        bool bad = false;
                        foreach (var so in scaleOffs)
                        {
                            float d = Dequant.Half(blk[so..]);
                            if (!float.IsFinite(d)) bad = true;
                        }
                        if (bad) { tr.ScaleNaNOrInf++; continue; }
                        float a = Math.Abs(Dequant.Half(blk[scaleOffs[0]..]));
                        if (a > scaleMax) scaleMax = a;
                        if (blockIdx % scaleStride == 0 && scaleN < scaleSample.Length) scaleSample[scaleN++] = a;
                    }
                }

                if (decode)
                {
                    int n = blocks * t.BlockSize;
                    Dequant.Decode(ti.TypeId, span[..(blocks * blockBytes)], vals);
                    for (int i = 0; i < n; i++, elemIdx++)
                    {
                        float v = vals[i];
                        if (float.IsNaN(v)) { tr.NaNCount++; continue; }
                        if (float.IsInfinity(v)) { tr.InfCount++; continue; }
                        float a = Math.Abs(v);
                        if (a > maxAbs) maxAbs = a;
                        if (elemIdx % stride == 0 && sampleN < sample.Length) sample[sampleN++] = a;
                    }
                    tr.ValuesChecked += n;
                }
                done += want;
            }
        }

        if (decode)
        {
            tr.MaxAbs = maxAbs;
            tr.MedianAbs = RobustTypical(sample.AsSpan(0, sampleN));
            tr.OutlierRatio = tr.MedianAbs > 0 ? maxAbs / tr.MedianAbs : 0;
        }
        if (scaleOffs is not null && scaleN > 0)
        {
            double typical = RobustTypical(scaleSample.AsSpan(0, scaleN));
            tr.ScaleOutlierRatio = typical > 0 ? scaleMax / typical : 0;
            if (!decode) { tr.MaxAbs = scaleMax; tr.MedianAbs = typical; }
        }
        if (ih is not null) tr.Sha256 = Convert.ToHexString(ih.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>Median of |x|, ignoring exact zeros when the median itself is zero.</summary>
    internal static double RobustTypical(Span<float> absValues)
    {
        if (absValues.Length == 0) return 0;
        var copy = absValues.ToArray();
        Array.Sort(copy);
        double med = copy[copy.Length / 2];
        if (med > 0) return med;
        int firstNonZero = Array.FindIndex(copy, v => v > 0);
        if (firstNonZero < 0) return 0;
        return copy[firstNonZero + (copy.Length - firstNonZero) / 2];
    }

    /// <summary>Position embeddings legitimately hold many near-zero values; the outlier test skips them.</summary>
    internal static bool IsPositionEmbedding(string name) => name.Contains("position_embd", StringComparison.OrdinalIgnoreCase);

    /// <summary>MoE expert tensors: names like blk.N.ffn_gate_exps.weight with 3 or more dimensions.</summary>
    internal static bool IsMoeExpertTensor(string name, ulong[] dims) =>
        name.Contains("_exps", StringComparison.OrdinalIgnoreCase) && dims.Length >= 3 && dims.Count(d => d > 1) >= 3;

    private static bool IsEmbeddingLike(string name) =>
        name.Contains("token_embd", StringComparison.Ordinal) || name.StartsWith("output", StringComparison.Ordinal) ||
        name.Contains("embed", StringComparison.OrdinalIgnoreCase) || name.Contains("lm_head", StringComparison.Ordinal);

    private static void TensorFindings(ModelReport report, ScanOptions o)
    {
        int fullyZero = 0;
        foreach (var t in report.Tensors)
        {
            if (t.Missing || t.BytesRead == 0) continue;
            if (t.NaNCount > 0 || t.InfCount > 0)
            {
                var parts = new List<string>();
                if (t.NaNCount > 0) parts.Add($"{t.NaNCount:N0} NaN");
                if (t.InfCount > 0) parts.Add($"{t.InfCount:N0} infinite");
                report.Add(Severity.Bad, "nan-inf", $"Has {string.Join(" and ", parts)} weight values. A model with these gives garbage or crashes. Re-download it.", t.Name, t.File);
            }
            else if (t.ScaleNaNOrInf > 0)
            {
                report.Add(Severity.Bad, "bad-scale", $"{t.ScaleNaNOrInf:N0} quant block(s) have a NaN or infinite scale, which breaks every weight in those blocks. Re-download it.", t.Name, t.File);
            }

            ulong elems = 1; int bigDims = 0;
            foreach (var d in t.Dims) { elems *= Math.Max(1UL, d); if (d > 1) bigDims++; }
            bool eligible = bigDims >= 2 && (long)elems >= o.MinElementsForOutlier && !IsPositionEmbedding(t.Name);
            if (eligible)
            {
                bool scaleBased = t.Depth == CheckDepth.ScalesOnly;
                double ratio = scaleBased ? t.ScaleOutlierRatio : t.OutlierRatio;
                string what = scaleBased ? "block scale" : "weight";
                if (ratio >= o.WarnRatio && t.MaxAbs >= o.OutlierMinAbs)
                {
                    var sev = ratio >= o.BadRatio ? Severity.Bad : Severity.Warning;
                    report.Add(sev, "outlier",
                        $"Largest {what} {t.MaxAbs.ToString("G4", CultureInfo.InvariantCulture)} is {ratio:N0}x the typical size {t.MedianAbs.ToString("G3", CultureInfo.InvariantCulture)}. " +
                        (sev == Severity.Bad ? "That is far outside anything a trained model holds, so the data is almost certainly damaged." : "That is unusual and can mean damage; compare with another copy if answers look wrong."),
                        t.Name, t.File);
                }
            }

            if (t.BlocksChecked > 0 && (long)elems >= 4096)
            {
                if (t.ZeroBlocks == t.BlocksChecked)
                {
                    fullyZero++;
                    report.Add(Severity.Warning, "zero-tensor", "Every block is zero. Real weights are almost never all zero.", t.Name, t.File);
                }
                else if (!IsEmbeddingLike(t.Name) && (double)t.ZeroBlocks / t.BlocksChecked >= o.ZeroBlockWarnFraction)
                {
                    report.Add(Severity.Warning, "zero-blocks", $"{100.0 * t.ZeroBlocks / t.BlocksChecked:F0}% of its blocks are all zero. That often means part of the file was never written.", t.Name, t.File);
                }
            }
        }
        if (fullyZero >= o.FullyZeroTensorsBad)
            report.Add(Severity.Bad, "zero-tensors", $"{fullyZero} tensors are entirely zero. Large parts of the model are missing. Re-download it.");
    }

    private static void CheckDuplicates(ModelReport report)
    {
        foreach (var grp in report.Tensors.GroupBy(t => t.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
            report.Add(Severity.Bad, "duplicate", $"This tensor name appears {grp.Count()} times. Loaders will refuse the model.", grp.Key);
    }

    private static long? AsLong(object? v) => v switch
    {
        byte b => b, sbyte sb => sb, ushort us => us, short s => s, uint ui => ui, int i => i, ulong ul => (long)ul, long l => l, _ => null,
    };

    private static void CheckSplitSet(ModelReport report, List<(string Path, string? From, GgufFile? Header)> headers, SplitSet.SplitName? split)
    {
        long totalTensors = 0;
        long? declared = null;
        var present = new HashSet<long>();
        foreach (var (p, from, g) in headers)
        {
            if (g is null) continue;
            var fileName = Path.GetFileName(p);
            var sn = string.IsNullOrEmpty(from) ? SplitSet.Parse(fileName) : SplitSet.Parse(Path.GetFileName(from));
            totalTensors += g.Tensors.Count;
            g.Metadata.TryGetValue("split.no", out var no);
            g.Metadata.TryGetValue("split.count", out var cnt);
            var noL = AsLong(no);
            var cntL = AsLong(cnt);
            if (cntL is long declaredCount) declared = declaredCount;
            if (noL is long partNo) present.Add(partNo + 1);
            if (no is null || cnt is null)
            {
                report.Add(Severity.Warning, "split-meta", "This part has no split.no / split.count metadata, so the set cannot be cross-checked.", file: fileName);
                continue;
            }
            if (sn is not null && noL != sn.Number - 1)
            {
                string which = string.IsNullOrEmpty(from) ? "the file name" : "the part name";
                report.Add(Severity.Bad, "split-order", $"Its metadata says it is part {noL + 1}, but {which} says part {sn.Number}. Parts may be mixed up from different downloads.", file: fileName);
            }
            if (split is not null && cntL != split.Count)
                report.Add(Severity.Bad, "split-count", $"Its metadata says the set has {cntL} parts, but the file names say {split.Count}. Parts may come from different downloads.", file: fileName);
        }
        int expect = split?.Count ?? (declared is long declaredParts ? (int)declaredParts : headers.Count);
        if (declared is long want && want > headers.Count && !report.Findings.Any(f => f.Code == "split-missing"))
        {
            for (long n = 1; n <= want; n++)
                if (!present.Contains(n))
                    report.Add(Severity.Bad, "split-missing", $"Part {n} of this {want}-part model is missing. The model cannot load without every part.");
        }
        var first = headers.FirstOrDefault(h => h.Header is not null).Header;
        if (first is not null && first.Metadata.TryGetValue("split.tensors.count", out var tc) && AsLong(tc) is long expectedTensors
            && headers.Count == expect && headers.All(h => h.Header is not null) && expectedTensors != totalTensors)
            report.Add(Severity.Bad, "split-tensors", $"The set should hold {expectedTensors} tensors but its parts hold {totalTensors}. Parts may come from different downloads.");
    }

    private static void MergeMetadata(ModelReport report, List<(string Path, string? From, GgufFile? Header)> headers)
    {
        var first = new Dictionary<string, (object? Value, string File)>(StringComparer.Ordinal);
        foreach (var (path, _, g) in headers)
        {
            if (g is null) continue;
            var file = Path.GetFileName(path);
            foreach (var kv in g.Metadata)
            {
                if (MetaValue.IsSplitBookkeeping(kv.Key)) continue;
                if (!first.TryGetValue(kv.Key, out var prev))
                {
                    first[kv.Key] = (kv.Value, file);
                    continue;
                }
                if (MetaValue.Same(prev.Value, kv.Value)) continue;
                report.Add(Severity.Warning, "metadata-conflict",
                    "Metadata key '" + kv.Key + "' differs between parts: '" + MetaText(prev.Value) + "' in " + prev.File + " and '" + MetaText(kv.Value) + "' in " + file + ".",
                    file: file);
            }
        }
    }

    private static void InspectPartText(ModelReport report, List<(string Path, string? From, GgufFile? Header)> headers)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, _, g) in headers)
        {
            if (g is null) continue;
            var file = Path.GetFileName(path);
            foreach (var kv in g.Metadata)
            {
                if (!MetaValue.IsPrompt(kv.Key) || kv.Value is not string text || text.Length == 0) continue;
                if (!seen.Add(text)) continue;
                var finding = TemplateCheck.InspectIntoReport(report, "GGUF " + kv.Key + " in " + file, text, MetaValue.IsSystemPrompt(kv.Key));
                if (finding is not null) report.PartPromptHits.Add((text, finding));
            }
        }
    }

    private static void WriteSplitSummary(ModelReport report)
    {
        var names = string.Join(", ", report.Files.Select(PartNames.Label));
        int have = report.Files.Count;
        int expected = have;
        if (report.Info.TryGetValue("parts", out var recorded) && int.TryParse(recorded, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > have)
            expected = n;
        string lead = have == expected
            ? have.ToString(CultureInfo.InvariantCulture) + " parts"
            : have.ToString(CultureInfo.InvariantCulture) + " of " + expected.ToString(CultureInfo.InvariantCulture) + " parts";
        string hashed = Fmt.HashedOf(report.BytesHashed, report.TotalBytes);
        report.Info["part_files"] = names;
        report.Info["hashed"] = hashed;
        report.Add(Severity.Info, "split-summary", "Coverage: " + lead + " (" + names + "). Hashed " + hashed + ".");
    }

    private static string MetaText(object? value)
    {
        if (value is null) return "(none)";
        if (value is string s) return s.Length <= 80 ? s : s[..80] + "...";
        if (value is bool b) return b ? "true" : "false";
        return Convert.ToString(value, CultureInfo.InvariantCulture) ?? value.GetType().Name;
    }

    private static void LabelCheck(ModelReport report, GgufFile? first, string fileStem)
    {
        var weights = report.Tensors.Where(t => t.Bytes is not null && t.Dims.Count(d => d > 1) >= 2).ToList();
        // Same rule as Check 6 (LabelRealityCheck): block weights decide the quant. A large embedding table
        // stored in another type (for example per_layer_token_embd in an Unsloth dynamic quant) must not
        // make the label look wrong when the block weights match it.
        var blockWeights = weights.Where(t => BlockTensor.IsMatch(t.Name)).ToList();
        if (blockWeights.Count > 0) weights = blockWeights;
        long totalBytes = weights.Sum(t => t.Bytes!.Value);
        double totalElems = report.Tensors.Where(t => t.Bytes is not null).Sum(t => t.Dims.Aggregate(1.0, (a, d) => a * d));
        long allBytes = report.Tensors.Where(t => t.Bytes is not null).Sum(t => t.Bytes!.Value);
        if (totalElems > 0) report.Info["bits_per_weight"] = (allBytes * 8.0 / totalElems).ToString("F2", CultureInfo.InvariantCulture);
        if (totalBytes > 0)
        {
            var mix = weights.GroupBy(t => t.Type).Select(g => (Type: g.Key, Share: (double)g.Sum(t => t.Bytes!.Value) / totalBytes))
                .OrderByDescending(x => x.Share).ToList();
            report.Info["type_mix"] = string.Join(", ", mix.Select(m => $"{m.Type} {m.Share * 100:F0}%"));

            string? metaLabel = null;
            if (first is not null && first.Metadata.TryGetValue("general.file_type", out var ft) && AsLong(ft) is long ftId)
                metaLabel = Labels.FromFileType((int)ftId) ?? $"file_type {ftId}";
            var nameLabel = Labels.FromFileName(fileStem);
            if (metaLabel is not null) report.Info["label_metadata"] = metaLabel;
            if (nameLabel is not null) report.Info["label_filename"] = nameLabel;

            if (metaLabel is not null && nameLabel is not null && Labels.PrimaryTypes(metaLabel) is not null
                && !metaLabel.StartsWith(nameLabel, StringComparison.OrdinalIgnoreCase) && !nameLabel.StartsWith(metaLabel, StringComparison.OrdinalIgnoreCase)
                && !Labels.SameFamily(metaLabel, nameLabel))
                report.Add(Severity.Warning, "label-mismatch", $"The file name says {nameLabel}, but the file's own metadata says {metaLabel}. It may have been renamed or mislabeled.");

            var label = metaLabel ?? nameLabel;
            var prim = label is null ? null : Labels.PrimaryTypes(label);
            if (prim is not null)
            {
                var primNames = prim.Select(GgmlTypes.NameOf).ToHashSet(StringComparer.Ordinal);
                var families = primNames.Select(Labels.Family).ToHashSet(StringComparer.Ordinal);
                double share = mix.Where(m => primNames.Contains(m.Type) || families.Contains(Labels.Family(m.Type))).Sum(m => m.Share);
                if (share < 0.10)
                    report.Add(Severity.Warning, "label-actual", $"It is labeled {label}, but only {share * 100:F0}% of its weight data is {string.Join("/", primNames)}; most is {mix[0].Type} ({mix[0].Share * 100:F0}%). The label does not match what is inside.");
            }
        }
    }

    private static void Coverage(ModelReport report)
    {
        var live = report.Tensors.Where(t => !t.Missing).ToList();
        int v = live.Count(t => t.Depth == CheckDepth.Values), s = live.Count(t => t.Depth == CheckDepth.ScalesOnly), n = live.Count(t => t.Depth == CheckDepth.NotChecked);
        report.Info["coverage"] = $"{v} tensors value-checked, {s} scale-checked, {n} layout-only";
        if (s > 0)
            report.Add(Severity.Info, "coverage-scales", $"{s} tensor(s) use types this tool checks by block scale only ({string.Join(", ", live.Where(t => t.Depth == CheckDepth.ScalesOnly).Select(t => t.Type).Distinct())}).");
        if (n > 0)
            report.Add(Severity.Info, "coverage-layout", $"{n} tensor(s) use types whose values are not checked, only their layout ({string.Join(", ", live.Where(t => t.Depth == CheckDepth.NotChecked).Select(t => t.Type).Distinct())}).");
    }
}

/// <summary>
/// Printed sizes. Units are decimal: 1 KB = 1,000 bytes, 1 MB = 1,000,000 bytes,
/// 1 GB = 1,000,000,000 bytes, 1 TB = 1,000,000,000,000 bytes.
/// A limit that is not one of those round sizes is printed with <see cref="ExactBytes"/>.
/// </summary>
public static class Fmt
{
    /// <summary>Grouped exact count, for a limit that is not a decimal KB, MB, or GB. Example: "1,048,576 bytes".</summary>
    public static string ExactBytes(long bytes) => bytes.ToString("#,0", CultureInfo.InvariantCulture) + " bytes";

    public static string Bytes(long b)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = b; int i = 0;
        while (v >= 1000 && i < u.Length - 1) { v /= 1000; i++; }
        return i == 0 ? $"{b} B" : v.ToString(v >= 100 ? "F0" : "F1", CultureInfo.InvariantCulture) + " " + u[i];
    }

    /// <summary>Hash progress: "12.4 / 21.5 GB (58%)". Uses MB when the total is under 1 GB (1,000,000,000 bytes).</summary>
    public static string ProgressBytes(long done, long total)
    {
        const double MB = 1000.0 * 1000.0;
        const double GB = MB * 1000.0;
        bool gb = total >= GB;
        double unit = gb ? GB : MB;
        int pct = total <= 0 ? 0 : (int)Math.Min(100, Math.Floor(done * 100.0 / total));
        return (done / unit).ToString("0.0", CultureInfo.InvariantCulture) + " / " + (total / unit).ToString("0.0", CultureInfo.InvariantCulture)
            + (gb ? " GB (" : " MB (") + pct.ToString(CultureInfo.InvariantCulture) + "%)";
    }

    /// <summary>One phase against the real size of every part: "Checking tensors... 20.1 / 42.4 GB (47%)".</summary>
    public static string PhaseLine(string stage, long done, long total)
    {
        string phase = string.Equals(stage, "hash", StringComparison.Ordinal) ? "Hashing" : "Checking tensors";
        return phase + "... " + ProgressBytes(done, total);
    }

    /// <summary>"1.0 GB of 2.0 GB (1000000000 of 2000000000 bytes)", or a smaller unit under 1 GB, plus the exact byte counts.</summary>
    public static string HashedOf(long done, long total)
    {
        const double gb = 1000d * 1000d * 1000d;
        string amount = (done >= gb || total >= gb)
            ? (done / gb).ToString("0.0", CultureInfo.InvariantCulture) + " GB of " + (total / gb).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
            : Bytes(done) + " of " + Bytes(total);
        return amount + " (" + done.ToString(CultureInfo.InvariantCulture) + " of " + total.ToString(CultureInfo.InvariantCulture) + " bytes)";
    }
}

/// <summary>The name to show for one part: the original part name when the caller supplied one.</summary>
internal static class PartNames
{
    public static string Label(FileReport file)
    {
        if (!string.IsNullOrWhiteSpace(file.SourceName))
        {
            var name = Path.GetFileName(file.SourceName.Trim());
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        return Path.GetFileName(file.Path);
    }
}

/// <summary>Byte ranges read from one file; UnionLength counts overlapping ranges once.</summary>
internal sealed class ReadRanges
{
    private readonly List<(long Start, long End)> _ranges = new();

    public void Add(long start, long length)
    {
        if (length <= 0) return;
        lock (_ranges) _ranges.Add((start, start + length));
    }

    public long UnionLength()
    {
        lock (_ranges)
        {
            if (_ranges.Count == 0) return 0;
            var sorted = _ranges.OrderBy(r => r.Start).ToList();
            long total = 0, curStart = sorted[0].Start, curEnd = sorted[0].End;
            for (int i = 1; i < sorted.Count; i++)
            {
                if (sorted[i].Start > curEnd) { total += curEnd - curStart; curStart = sorted[i].Start; curEnd = sorted[i].End; }
                else if (sorted[i].End > curEnd) curEnd = sorted[i].End;
            }
            return total + (curEnd - curStart);
        }
    }
}

/// <summary>
/// Bytes finished for one phase of a multi-part scan, measured against the real size of every part.
/// Tensor bytes can finish below that size because headers are not tensor data. Hash bytes count the files themselves.
/// </summary>
internal sealed class CoverageMeter
{
    private long _tensor;
    private long _hashed;
    public long FilesTotal { get; }

    public CoverageMeter(long filesTotal)
    {
        FilesTotal = filesTotal < 0 ? 0 : filesTotal;
    }

    public void AddTensor(long n) { if (n > 0) Interlocked.Add(ref _tensor, n); }
    public void AddHashed(long n) { if (n > 0) Interlocked.Add(ref _hashed, n); }
    public long TensorShown => Math.Min(Interlocked.Read(ref _tensor), FilesTotal);
    public long HashShown => Math.Min(Interlocked.Read(ref _hashed), FilesTotal);
}