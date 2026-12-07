using GgufHealthCheck.Cli;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
return CliApp.Run(args, Console.Out, Console.Error, cts.Token);
