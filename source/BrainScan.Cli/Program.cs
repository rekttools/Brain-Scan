using BrainScan.Cli;
using RektTools.Banner;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

// The rekt.tools banner only shows on a live terminal, never in JSON, quiet, piped or redirected output.
bool noBanner = args.Contains("--no-banner");
var rest = args.Where(a => a != "--no-banner").ToArray();
bool machine = rest.Any(a => a is "--json" or "-q" or "--quiet");
bool shown = !noBanner && RektBanner.TryWriteToConsole("brain scan", CliApp.ToolVersion + "  (read-only; offline unless you add --online)", machine);
if (shown) Console.Out.WriteLine();
if (shown && rest.Contains("--version")) return CliApp.ExitGood;
return CliApp.Run(rest, Console.Out, Console.Error, cts.Token);
