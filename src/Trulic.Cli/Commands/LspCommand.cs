using System.Diagnostics.CodeAnalysis;
using Spectre.Console.Cli;
using Trulic.Lsp;

namespace Trulic.Cli.Commands;

public sealed class LspCommand : AsyncCommand
{
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The standard input/output streams back the language server for the whole process lifetime and are released at process exit; disposing them here would close the LSP transport.")]
    protected override async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        try
        {
            await TrulicLanguageServer.StartAsync(
                Console.OpenStandardInput(),
                Console.OpenStandardOutput(),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ctrl+C stops the server; stdout is the transport, so nothing is printed.
            return CompileCommand.CancelledExitCode;
        }
        return 0;
    }
}
