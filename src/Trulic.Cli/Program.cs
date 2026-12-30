using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli;
using Trulic.Cli.Build;
using Trulic.Cli.Output;
using Trulic.Cli.ProofChecking;
using Trulic.Verification;

if (args is ["-v"] or ["--version"])
{
    Console.WriteLine(TrulicVersion.Current);
    return 0;
}

if (InternalProofWorker.TryRun(args) is { } workerExitCode)
    return workerExitCode;

CliOutput.ConfigureRedirectedWidth(AnsiConsole.Console, System.Console.IsOutputRedirected);

var app = new CommandApp();

app.Configure(config =>
{
    CliApp.Configure(config);
    if (args is ["compare", "rules", ..])
    {
        config.SetExceptionHandler((exception, _) =>
        {
            AnsiConsole.WriteLine(exception is CommandParseException or CommandRuntimeException
                ? "Invalid arguments. See trulic compare rules --help."
                : "Comparison incomplete. The command could not finish.");
            return 2;
        });
    }
    if (args is ["check", ..] or ["compile", ..] && args is not ["compile", "fix", ..]
        && args.Contains("--json", StringComparer.Ordinal))
    {
        // Spectre can reject the command line before it constructs the command settings.
        config.SetExceptionHandler((exception, _) =>
        {
            var command = args is ["compile", "replay", ..] ? "compile replay" : args[0];
            using var output = new CompactReport(command, json: true);
            output.Error(exception is CommandParseException
                ? "Invalid arguments. See trulic " + command + " --help."
                : "The command stopped before it could finish.");
            return output.Write(1);
        });
    }
});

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
