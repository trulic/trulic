using Spectre.Console.Cli;
using Trulic.Lsp;

namespace Trulic.Cli.Commands;

public sealed class LspCommand : AsyncCommand
{
    protected override async Task<int> ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        await TrulicLanguageServer.StartAsync(
            Console.OpenStandardInput(),
            Console.OpenStandardOutput(),
            cancellationToken).ConfigureAwait(false);
        return 0;
    }
}
