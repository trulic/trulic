using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli;
using Trulic.Cli.Output;
using Trulic.Cli.ProofChecking;

if (InternalProofWorker.TryRun(args) is { } workerExitCode)
    return workerExitCode;

CliOutput.ConfigureRedirectedWidth(AnsiConsole.Console, System.Console.IsOutputRedirected);

var app = new CommandApp();

app.Configure(CliApp.Configure);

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
