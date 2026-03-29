using Spectre.Console.Cli;
using Trulic.Lsp;

namespace Trulic.Cli.Commands;

public sealed class LspCommand : AsyncCommand
{
    public override async Task<int> ExecuteAsync(CommandContext context)
    {
        await TrulicLanguageServer.StartAsync(
            Console.OpenStandardInput(),
            Console.OpenStandardOutput()).ConfigureAwait(false);
        return 0;
    }
}
