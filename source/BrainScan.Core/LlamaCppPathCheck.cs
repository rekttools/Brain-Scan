namespace BrainScan.Core;

/// <summary>
/// An explicit <c>--llama-cpp</c> path must be a readable executable file.
/// Omitted paths are not checked here; loader discovery stays in <see cref="LoadCheck"/>.
/// </summary>
internal static class LlamaCppPathCheck
{
    /// <summary>
    /// Null when <paramref name="path"/> can be read as an executable file.
    /// Otherwise a plain-English sentence that names the path.
    /// </summary>
    public static string? Problem(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "The llama.cpp path could not be read.";

        try
        {
            string full = Path.GetFullPath(path);
            if (Directory.Exists(full) || !File.Exists(full))
                return Named(path);
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (!stream.CanRead)
                return Named(path);
            if (LacksUnixExecuteBit(full))
                return Named(path);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Named(path);
        }
    }

    private static string Named(string path) => "The llama.cpp path could not be read: " + path;

    /// <summary>On Unix, a file with no execute bit is not an executable. Windows has no such bit.</summary>
    private static bool LacksUnixExecuteBit(string full)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD())
        {
            var mode = File.GetUnixFileMode(full);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0;
        }
        return false;
    }
}
