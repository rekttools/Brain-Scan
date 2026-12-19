using System.Security.Cryptography;

namespace BrainScan.Core;

/// <summary>
/// Temporary Ollama model for prompt tests and the load test on a standalone GGUF file.
/// Created with "ollama create" from a tiny Modelfile (FROM the file), and always removed afterwards.
/// </summary>
internal sealed class TempOllamaModel
{
    public string? Name { get; private set; }
    public string? Note { get; private set; }
    private string? _dir;
    private IProcessRunner? _process;
    private string _ollamaExe = "ollama";

    /// <summary>Finds an installed Ollama model whose manifest lists this file's SHA-256, or null.</summary>
    public static string? FindExistingByDigest(CheckOptions options, string? sha256)
    {
        if (string.IsNullOrWhiteSpace(sha256)) return null;
        var hex = sha256.Trim().ToLowerInvariant();
        foreach (var root in OllamaModels.Roots(options))
        {
            var manifests = Path.Combine(root, "manifests");
            if (!Directory.Exists(manifests)) continue;
            var eo = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(manifests, "*", eo).ToList(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var file in files)
            {
                try
                {
                    var fi = new FileInfo(file);
                    if (fi.Length == 0 || fi.Length > 1L << 20) continue;
                    var text = File.ReadAllText(file);
                    if (!text.Contains(hex, StringComparison.OrdinalIgnoreCase)) continue;
                    var parts = Path.GetRelativePath(manifests, file).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2) continue;
                    return OllamaNameIndex.NameFor(parts);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return null;
    }

    private static string? FindOllamaExe()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "ollama.exe" } : new[] { "ollama" };
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (OperatingSystem.IsWindows())
            dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama"));
        foreach (var d in dirs)
            foreach (var n in names)
            {
                try { var p = Path.Combine(d.Trim('"'), n); if (File.Exists(p)) return p; } catch (ArgumentException) { }
            }
        return null;
    }

    /// <summary>Creates the temporary model. Returns null (with Note set) when it could not be created.</summary>
    public string? Create(string ggufPath, IProcessRunner process, IProgress<string>? progress, CancellationToken ct = default)
    {
        _process = process;
        var exe = FindOllamaExe();
        if (exe is null && process is ProcessRunner)
        {
            Note = "The ollama program was not found, so no temporary Ollama model was created.";
            return null;
        }
        _ollamaExe = exe ?? "ollama";
        var full = Path.GetFullPath(ggufPath);
        if (full.Contains('"') || full.Any(c => c < ' '))
        {
            Note = "The file path contains a quote or control character, so no temporary Ollama model was created.";
            return null;
        }
        var name = "brainscan-tmp-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        _dir = Path.Combine(Path.GetTempPath(), name);
        Directory.CreateDirectory(_dir);
        var modelfile = Path.Combine(_dir, "Modelfile");
        File.WriteAllText(modelfile, "FROM \"" + full + "\"\n");
        Name = name; // remember before creating, so cleanup removes it even if create fails halfway
        progress?.Report("Creating temporary Ollama model...");
        ProcessResult r;
        try { r = process.Run(_ollamaExe, "create " + name + " -f \"" + modelfile + "\"", 30 * 60 * 1000, ct); }
        catch (OperationCanceledException) { Cleanup(progress); throw; }
        if (!r.Ok)
        {
            Note = "The temporary Ollama model could not be created" + (string.IsNullOrWhiteSpace(r.Error) ? "." : ": " + r.Error);
            return null;
        }
        return name;
    }

    /// <summary>Removes the temporary model and its Modelfile. Safe to call more than once.</summary>
    public void Cleanup(IProgress<string>? progress)
    {
        if (Name is not null && _process is not null)
        {
            progress?.Report("Unloading & cleaning up...");
            try { _process.Run(_ollamaExe, "rm " + Name, 60 * 1000, new CancellationTokenSource(TimeSpan.FromSeconds(60)).Token); } catch (Exception) { }
            Name = null;
        }
        if (_dir is not null)
        {
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            _dir = null;
        }
    }
}
