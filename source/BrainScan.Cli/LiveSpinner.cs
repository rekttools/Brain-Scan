using System.Globalization;
using System.Text;
using BrainScan.Core;

namespace BrainScan.Cli;

/// <summary>
/// Live spinner with a status message on one overwriting line (stderr), for interactive consoles only.
/// A background timer redraws the line about every 100 ms, so the spinner keeps moving even while a
/// slow step reports nothing. Never writes spinner frames or carriage returns when disabled
/// (--json, -q/--quiet, redirected output, or a test writer).
/// </summary>
internal sealed class LiveSpinner : IDisposable
{
    private static readonly string[] BrailleFrames = { "⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏" };
    private static readonly string[] AsciiFrames = { "|", "/", "-", "\\" };

    private readonly TextWriter _out;
    private readonly bool _enabled;
    private readonly string[] _frames;
    private readonly object _lock = new();
    private readonly Timer? _timer;
    private string _status = "";
    private int _frame;
    private int _lastLen;
    private bool _stopped;

    public bool Enabled => _enabled;

    public LiveSpinner(TextWriter output, bool enabled, bool? braille = null)
    {
        _out = output;
        _enabled = enabled;
        _frames = (braille ?? UseBraille()) ? BrailleFrames : AsciiFrames;
        if (_enabled) _timer = new Timer(_ => Tick(), null, 0, 100);
    }

    /// <summary>True when the console can show Braille spinner frames (UTF-8 output and not TERM=dumb).</summary>
    public static bool UseBraille()
    {
        try
        {
            if (string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.OrdinalIgnoreCase)) return false;
            return Console.OutputEncoding.CodePage == Encoding.UTF8.CodePage;
        }
        catch { return false; }
    }

    /// <summary>Changes the status text shown after the spinner. The text is sanitized (RT-01).</summary>
    public void Status(string text)
    {
        if (!_enabled) return;
        var safe = TextSanitizer.Clean(text ?? "").Replace('\r', ' ').Replace('\n', ' ');
        lock (_lock)
        {
            if (_stopped) return;
            _status = safe;
            Draw();
        }
    }

    private void Tick()
    {
        lock (_lock)
        {
            if (_stopped) return;
            _frame = (_frame + 1) % _frames.Length;
            Draw();
        }
    }

    private void Draw()
    {
        var line = _frames[_frame] + " " + _status;
        int width = Width();
        if (line.Length > width) line = line[..width];
        int pad = Math.Max(0, _lastLen - line.Length);
        try
        {
            _out.Write("\r" + line + new string(' ', pad));
            _out.Flush();
        }
        catch (IOException) { }
        _lastLen = line.Length;
    }

    private static int Width()
    {
        try { int w = Console.WindowWidth; return w > 10 ? w - 1 : 200; }
        catch { return 200; }
    }

    /// <summary>Stops the timer and clears the spinner line.</summary>
    public void Stop()
    {
        if (!_enabled) return;
        DisposeTimerAndWait(_timer);
        DisposeTimerAndWait(_resumeTimer);
        lock (_lock)
        {
            if (_stopped) return;
            _stopped = true;
            try
            {
                if (_lastLen > 0) _out.Write("\r" + new string(' ', _lastLen) + "\r");
                _out.Flush();
            }
            catch (IOException) { }
            _lastLen = 0;
        }
    }

    /// <summary>Starts the spinner again after <see cref="Stop"/> (for example after one file in a folder scan failed).</summary>
    public void Resume()
    {
        if (!_enabled) return;
        lock (_lock)
        {
            if (!_stopped) return;
            _stopped = false;
            _lastLen = 0;
        }
        _resumeTimer = new Timer(_ => Tick(), null, 0, 100);
    }

    private Timer? _resumeTimer;

    /// <summary>Disposes a timer and waits (bounded) for a callback that is already running to finish.</summary>
    private static void DisposeTimerAndWait(Timer? timer)
    {
        if (timer is null) return;
        using var done = new ManualResetEvent(false);
        try { if (timer.Dispose(done)) done.WaitOne(2000); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        Stop();
        _timer?.Dispose();
        _resumeTimer?.Dispose();
    }

    /// <summary>Formats hash progress with decimal units: "12.4 / 21.5 GB (58%)" (MB when the total is under 1 GB).</summary>
    public static string FormatBytes(long done, long total) => Fmt.ProgressBytes(done, total);
}
