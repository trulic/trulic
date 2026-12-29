using System.ComponentModel;
using Spectre.Console.Cli;

namespace Trulic.Cli.Commands;

public sealed class ShowOptions : MapOptions
{
    [CommandArgument(0, "<TARGET>"), Description("Module or declaration, such as Commerce.Orders.Order.Pay")]
    public string Target { get; init; } = "";

    [CommandOption("--callers"), Description("Show direct Trulic callers and selected .NET paths")]
    public bool Callers { get; init; }

    [CommandOption("--examples"), Description("Show authored examples and available results")]
    public bool Examples { get; init; }

    [CommandOption("--obligations"), Description("Show verification obligations and missing evidence")]
    public bool Obligations { get; init; }

    [CommandOption("--mutation"), Description("Show mutation results from the current guide")]
    public bool Mutation { get; init; }

    [CommandOption("--review"), Description("Review the contract, decisions, questions, evidence and callers together")]
    public bool Review { get; init; }
}

public sealed class ShowCommand : Command<ShowOptions>
{
    protected override int Execute(CommandContext context, ShowOptions settings, CancellationToken cancellationToken) =>
        InspectionCommand.Run(settings, cancellationToken);
}
