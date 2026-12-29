namespace BrainScan.Core;

public enum Verdict { Good = 0, Warning = 1, Bad = 2 }

public enum Severity { Info = 0, Warning = 1, Bad = 2 }

public enum ScanMode { Full = 1 }

/// <summary>One plain-language finding.</summary>
public sealed record Finding(Severity Severity, string Code, string Message, string? Tensor = null, string? File = null)
{
    public override string ToString() => Tensor is null ? $"[{Severity}] {Message}" : $"[{Severity}] {Tensor}: {Message}";
}

/// <summary>What the scanner measured for one tensor.</summary>
public sealed class TensorReport
{
    public required string Name { get; init; }
    public required string Type { get; init; }
    public required ulong[] Dims { get; init; }
    public required string File { get; init; }
    public long Offset { get; init; }
    public long? Bytes { get; init; }
    public CheckDepth Depth { get; set; }
    public long BytesRead { get; set; }
    public long ValuesChecked { get; set; }
    public long NaNCount { get; set; }
    public long InfCount { get; set; }
    public double MaxAbs { get; set; }
    public double MedianAbs { get; set; }
    /// <summary>MaxAbs divided by the typical (median) magnitude; 0 when not measured.</summary>
    public double OutlierRatio { get; set; }
    public long ScaleNaNOrInf { get; set; }
    public double ScaleOutlierRatio { get; set; }
    public long ZeroBlocks { get; set; }
    public long BlocksChecked { get; set; }
    /// <summary>Always false. Every tensor is read in full. Kept so reports stay the same shape.</summary>
    public bool Sampled { get; set; }
    public bool Missing { get; set; }
    public string? Sha256 { get; set; }
}

/// <summary>One physical file in a model (one shard for split models).</summary>
public sealed class FileReport
{
    public required string Path { get; init; }
    public long Length { get; init; }
    public uint Version { get; set; }
    public int TensorCount { get; set; }
    public long DataOffset { get; set; }
    public uint Alignment { get; set; }
    public long TrailingZeroBytes { get; set; }
    public string? Sha256 { get; set; }
    public bool HeaderOk { get; set; }
    /// <summary>Original part name when the file on disk has another name, such as an Ollama blob.</summary>
    public string? SourceName { get; init; }
}

/// <summary>Result for one model (a single file or a full split set).</summary>
public sealed class ModelReport
{
    public required string Path { get; init; }
    public string DisplayName => System.IO.Path.GetFileName(Path);
    /// <summary>For an Ollama blob (sha256-HEX in a blobs folder): the model:tag names from the manifests. Empty otherwise.</summary>
    public IReadOnlyList<string> ModelNames { get; private set; } = Array.Empty<string>();
    /// <summary>True when the file is an Ollama blob, whether or not any manifest lists it.</summary>
    public bool IsOllamaBlob { get; private set; }
    /// <summary>Marks this report as an Ollama blob and sets its names (empty when no manifest lists it).</summary>
    public void SetOllamaNames(IReadOnlyList<string> names) { IsOllamaBlob = true; ModelNames = names; }
    private IReadOnlyList<string>? NamesOrNull => IsOllamaBlob ? ModelNames : null;
    /// <summary>Short name for tables: the Ollama names when known, else the file name.</summary>
    public string Label => OllamaNameIndex.ShortLabel(Path, NamesOrNull);
    /// <summary>Name for headers and one-line output: the Ollama names plus the file name.</summary>
    public string FullLabel => OllamaNameIndex.FullLabel(Path, NamesOrNull);
    /// <summary>How to name a file mentioned by a finding: the full label for this report's own Ollama blob, else the file name.</summary>
    public string LabelForFile(string fileName) =>
        IsOllamaBlob && string.Equals(fileName, DisplayName, StringComparison.OrdinalIgnoreCase) ? FullLabel : fileName;
    public ScanMode Mode { get; init; }
    public List<FileReport> Files { get; } = new();
    public List<TensorReport> Tensors { get; } = new();
    public List<Finding> Findings { get; } = new();
    public Dictionary<string, string> Info { get; } = new(StringComparer.Ordinal);
    public long TotalBytes => Files.Sum(f => f.Length);
    public long BytesRead { get; set; }
    /// <summary>Bytes fed to the whole-file hash. For a multi-part model this is the sum of the part sizes.</summary>
    public long BytesHashed { get; set; }
    public TimeSpan Elapsed { get; set; }
    public string? ContentRoot { get; set; }
    /// <summary>Template and system-prompt texts inspected during a multi-part scan, paired with the finding they produced.</summary>
    internal List<(string Text, Finding Finding)> PartPromptHits { get; } = new();

    public Verdict Verdict => Findings.Count == 0 ? Verdict.Good : (Verdict)(int)Findings.Max(f => f.Severity);

    public int CountDepth(CheckDepth d) => Tensors.Count(t => t.Depth == d && !t.Missing);

    /// <summary>The most important findings first.</summary>
    public IEnumerable<Finding> Ordered => Findings.OrderByDescending(f => f.Severity);

    internal void Add(Severity s, string code, string msg, string? tensor = null, string? file = null)
        => Findings.Add(new Finding(s, code, msg, tensor, file));
}

/// <summary>Progress updates for UIs.</summary>
public readonly record struct ScanProgress(string File, int TensorsDone, int TensorsTotal, long BytesRead, string Stage, long BytesTotal = 0, long OverallDone = 0, long OverallTotal = 0);

/// <summary>Scan settings. Defaults are tuned to avoid false alarms; see README.</summary>
public sealed class ScanOptions
{
    public ScanMode Mode { get; set; } = ScanMode.Full;
    /// <summary>Outlier ratio (largest |w| / median |w|) that raises a Warning.</summary>
    public double WarnRatio { get; set; } = 5000;
    /// <summary>
    /// The largest absolute value must also reach this floor before an outlier is reported.
    /// Stops false alarms on tensors whose typical size is tiny (for example position embeddings,
    /// where a largest value of 0.3 can be 150,000x a median of 0.000002).
    /// </summary>
    public double OutlierMinAbs { get; set; } = 1.0;
    /// <summary>Outlier ratio that makes the file Bad.</summary>
    public double BadRatio { get; set; } = 100_000;
    /// <summary>Tensors with fewer elements (and all 1-D tensors) skip the outlier test.</summary>
    public long MinElementsForOutlier { get; set; } = 4096;
    public double ZeroBlockWarnFraction { get; set; } = 0.5;
    public long TailZeroWarnBytes { get; set; } = 4L << 20;
    public long TailZeroBadBytes { get; set; } = 32L << 20;
    public int FullyZeroTensorsBad { get; set; } = 3;
    /// <summary>Compute a SHA-256 for every tensor (forces reading every byte).</summary>
    public bool HashTensors { get; set; }
    /// <summary>Compute the SHA-256 of each whole file (one extra sequential read).</summary>
    public bool HashFiles { get; set; }
    /// <summary>Expected whole-file SHA-256 (single-file models only).</summary>
    public string? ExpectedSha256 { get; set; }
    /// <summary>Find and scan sibling shards of split models.</summary>
    public bool FollowSplits { get; set; } = true;
    public int MaxParallelism { get; set; } = Math.Max(1, Environment.ProcessorCount / 2);
    public int SampleTarget { get; set; } = 65_536;
    /// <summary>Reads Ollama manifests to name sha256 blobs. When null, each scan makes its own.</summary>
    public OllamaNameIndex? NameIndex { get; set; }
    /// <summary>When set, these files are the whole model and sibling names are not searched.</summary>
    public IReadOnlyList<ScanPart>? Parts { get; set; }
    /// <summary>Set only while a multi-part scan is running. Not the user's --full switch.</summary>
    internal bool ReadEntire { get; set; }
    /// <summary>Set only while a scan is running. Cleared before the scan returns.</summary>
    internal CoverageMeter? Meter { get; set; }
}

/// <summary>One file of a model supplied by the caller, usually one Ollama model layer.</summary>
public sealed class ScanPart
{
    public required string Path { get; init; }
    public string? FromName { get; init; }
}
