using System.Text;
using BrainScan.Cli;
using RektTools.Banner;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

// The rekt.tools banner only shows on a live terminal, never in JSON, quiet, piped or redirected output.
bool noBanner = args.Contains("--no-banner");
bool pause = args.Contains("--pause");
var rest = args.Where(a => a is not "--no-banner" and not "--pause").ToArray();
if (!Console.IsOutputRedirected && !Console.IsErrorRedirected)
{
    try { Console.OutputEncoding = Encoding.UTF8; } catch { }
}
bool machine = rest.Any(a => a is "--json" or "-q" or "--quiet");
bool shown = !noBanner && RektBanner.TryWriteToConsole("brain scan", CliApp.ToolVersion + "  (read-only; offline unless you add --online)", machine);
if (shown) Console.Out.WriteLine();

// rest already dropped --no-banner and --pause. Count 1 means this process owns the console.
bool doubleClick = CliUx.ShouldShowDoubleClickQuickstart(
    rest.Length,
    OperatingSystem.IsWindows(),
    CliUx.WindowsConsoleProcessCount(),
    Console.IsInputRedirected,
    Console.IsOutputRedirected,
    Console.IsErrorRedirected);

int code;
bool waitedForKey = false;
if (doubleClick)
{
    Console.Out.Write(CliUx.DoubleClickQuickstart);
    Console.Out.WriteLine();
    Console.Out.Write(CliUx.PressAnyKeyToClose);
    Console.Out.Flush();
    try { Console.ReadKey(intercept: true); } catch { }
    Console.Out.WriteLine();
    code = CliApp.ExitError;
    waitedForKey = true;
}
else
    code = (shown && rest.Contains("--version")) ? CliApp.ExitGood : CliApp.Run(rest, Console.Out, Console.Error, cts.Token);

if (pause && !Console.IsInputRedirected && !Console.IsOutputRedirected)
{
    if (!waitedForKey)
    {
        Console.Out.WriteLine();
        Console.Out.Write("Press Enter to close...");
        Console.Out.Flush();
        try { Console.ReadLine(); } catch { }
    }
}
return code;
