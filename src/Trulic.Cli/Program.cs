using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli;
using Trulic.Cli.Output;
using Trulic.Cli.ProofChecking;

if (InternalProofWorker.TryRun(args) is { } workerExitCode)
    return workerExitCode;

// Spectre (≥ 0.55) disables color/ANSI itself when stdout is redirected, but
// can't detect a terminal width there and collapses tables and help grids to
// the overflow ellipsis (#325). Pin a wide profile before the app parses args
// so help text and parse errors render in full too.
CliOutput.ConfigureRedirectedWidth(AnsiConsole.Console, System.Console.IsOutputRedirected);

var app = new CommandApp();

app.Configure(CliApp.Configure);

return await app.RunAsync(CliApp.Arguments(args)).ConfigureAwait(false);
