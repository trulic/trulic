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

// The first Ctrl+C cancels the command's token, so a build reports what it
// finished and exits 130; a second one ends the process at once.
using var cancellation = new CancellationTokenSource();
var cancelRequested = 0;
Console.CancelKeyPress += (_, press) =>
{
    if (Interlocked.Exchange(ref cancelRequested, 1) != 0) return;
    press.Cancel = true;
    try { cancellation.Cancel(); }
    catch (ObjectDisposedException) { /* The command already returned. */ }
};

return await app.RunAsync(CliApp.Arguments(args), cancellation.Token).ConfigureAwait(false);
