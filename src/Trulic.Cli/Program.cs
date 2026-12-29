using System.Runtime.CompilerServices;
using Trulic.Cli.Session;

using var cancellation = new CancellationTokenSource();
var cancelRequested = 0;
Console.CancelKeyPress += (_, press) =>
{
    if (Interlocked.Exchange(ref cancelRequested, 1) != 0) return;
    press.Cancel = true;
    try { cancellation.Cancel(); }
    catch (ObjectDisposedException) { /* The command already returned. */ }
};

// Fast-path `trulic check` through the warm background session BEFORE loading Spectre.Console,
// Trulic.Compiler, or Trulic.Verification assemblies.
if (await CheckSessionClient.TryFastRunCheckAsync(args, cancellation.Token).ConfigureAwait(false) is { } fastExitCode)
    return fastExitCode;

if (cancellation.IsCancellationRequested)
    return 130;

return await RunFullCliAsync(args, cancellation.Token).ConfigureAwait(false);

[MethodImpl(MethodImplOptions.NoInlining)]
static async Task<int> RunFullCliAsync(string[] args, CancellationToken cancellationToken)
{
    if (Trulic.Cli.ProofChecking.InternalProofWorker.TryRun(args) is { } workerExitCode)
        return workerExitCode;
    if (CheckSessionDaemon.TryRun(args) is { } daemonExitCode)
        return daemonExitCode;

    Trulic.Cli.Output.CliOutput.ConfigureRedirectedWidth(
        Spectre.Console.AnsiConsole.Console, System.Console.IsOutputRedirected);

    var app = new Spectre.Console.Cli.CommandApp();
    app.Configure(Trulic.Cli.CliApp.Configure);

    return await app.RunAsync(Trulic.Cli.CliApp.Arguments(args), cancellationToken).ConfigureAwait(false);
}
