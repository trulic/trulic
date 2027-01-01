using Spectre.Console.Cli;
using Spectre.Console.Cli.Help;
using Spectre.Console.Rendering;
using Trulic.Cli.Commands;
using Trulic.Cli.ComparePolicy;
using Trulic.Verification;

namespace Trulic.Cli;

public sealed record CommandRegistration(IReadOnlyList<string> Path, Type CommandType)
{
    public string Spelling => string.Join(' ', Path);
}

public static class CliApp
{
    private const string CompileBranch = "compile";
    private const string CompileFix = "fix";
    private const string CompileReplay = "replay";

    private const string SpectreDefaultCommand = "__default_command";

    private static readonly string[] HelpOptions = ["-h", "--help", "-?"];

    public static string[] Arguments(IReadOnlyList<string> args) => Arguments(args, out _);

    internal static string[] Arguments(IReadOnlyList<string> args, out CompareRoute compare)
    {
        ArgumentNullException.ThrowIfNull(args);
        var requestsHelp = args.Any(HelpOptions.Contains);
        compare = args is [var command, var argument and not SpectreDefaultCommand, ..]
            ? ComparePolicyFunctions.Route(command, argument, requestsHelp)
            : CompareRoute.Unchanged;
        if (compare == CompareRoute.Help) return [args[0], "--help"];
        if (compare == CompareRoute.Documents) return [args[0], SpectreDefaultCommand, .. args.Skip(1)];

        var isBuild = args.Count > 0 && CliPolicy.CliPolicyFunctions.NeedsCompileDefault(
            args[0], args.Count == 1 || (args[1] is not (CompileFix or CompileReplay or SpectreDefaultCommand)),
            requestsHelp);
        return isBuild ? [CompileBranch, SpectreDefaultCommand, .. args.Skip(1)] : [.. args];
    }

    public static void Configure(IConfigurator config) => Configure(config, null);

    public static void Configure(IConfigurator config, ICollection<CommandRegistration>? registrations)
    {
        ArgumentNullException.ThrowIfNull(config);

        config.SetApplicationName("trulic");
        config.SetApplicationVersion(TrulicVersion.Current);
        config.SetHelpProvider(new BranchDefaultHelpProvider(config.Settings));

        ICommandConfigurator AddRoot<TCommand>(string name)
            where TCommand : class, ICommand
        {
            registrations?.Add(new CommandRegistration([name], typeof(TCommand)));
            return config.AddCommand<TCommand>(name);
        }

        ICommandConfigurator AddUnder<TCommand>(
            IConfigurator<CommandSettings> branch, IReadOnlyList<string> branchPath, string name)
            where TCommand : class, ICommandLimiter<CommandSettings>
        {
            registrations?.Add(new CommandRegistration([.. branchPath, name], typeof(TCommand)));
            return branch.AddCommand<TCommand>(name);
        }

        // `trulic init` (#342): scaffold a buildable, toolchain-wired project.
        AddRoot<InitCommand>("init")
            .WithDescription("Scaffold a Trulic project: csproj + source generator, tool manifest, trulic.json, starter module")
            .WithExample("init")
            .WithExample("init", "my-domain", "--name", "Acme.Billing");

        string[] compilePath = [CompileBranch];

        config.AddBranch(CompileBranch, compile =>
        {
            compile.SetDescription("Build the system the root trulic.json holds: verify every claim and render its docs");

            // A bare `trulic compile` is the build (#922).
            registrations?.Add(new CommandRegistration(compilePath, typeof(CompileCommand)));
            compile.SetDefaultCommand<CompileCommand>();
            compile.AddExample("compile");
            compile.AddExample("compile", "--report", "junit=results.xml", "--report", "cobertura=coverage.xml");

            AddUnder<CompileReplayCommand>(compile, compilePath, CompileReplay)
                .WithDescription("Repeat an exploration failure and try smaller inputs")
                .WithExample("compile", "replay", "case.json");

            AddUnder<CompileFixCommand>(compile, compilePath, CompileFix)
                .WithDescription("Apply the automatic fixes and reprint every source in the canonical format")
                .WithExample("compile", "fix")
                .WithExample("compile", "fix", "--check");
        });

        config.AddBranch("decisions", branch =>
        {
            branch.SetDescription("Inspect business decisions and review individual targets");
            AddUnder<ListDecisionsCommand>(branch, ["decisions"], "list").WithDescription("List decisions and their targets");
            AddUnder<ShowDecisionCommand>(branch, ["decisions"], "show").WithDescription("Show one decision and its evidence");
            AddUnder<CheckDecisionsCommand>(branch, ["decisions"], "check").WithDescription("Check decision diagnostics for CI");
            AddUnder<ReviewDecisionCommand>(branch, ["decisions"], "review").WithDescription("Preview or confirm selected targets");
            AddUnder<AcknowledgeDecisionCommand>(branch, ["decisions"], "acknowledge").WithDescription("Acknowledge a removal, detachment or reopening");
        });

        AddRoot<ShowCommand>("show")
            .WithDescription("Inspect one module or declaration and its evidence")
            .WithExample("show", "Commerce.Orders.Order.Pay")
            .WithExample("show", "Commerce.Orders.Order.Pay", "--review");

        AddRoot<MapCommand>("map")
            .WithDescription("List declarations and trace possible .NET calls to rules")
            .WithExample("map")
            .WithExample("map", "--app", "Checkout.dll", "--assembly", "Domain.dll");

        AddRoot<CheckCommand>("check")
            .WithDescription("Check source errors and run only the examples affected by an edit or matching a named declaration")
            .WithExample("check")
            .WithExample("check", "Commerce.Shipping.ShippingFee");

        AddRoot<DiscoverCommand>("discover")
            .WithDescription("Find limits on numeric results that no claim states, and an input that breaks each false one")
            .WithExample("discover")
            .WithExample("discover", "Fees.ShippingFee");

        AddRoot<MigrateCommand>("migrate")
            .WithDescription("Preview an upgrade offline and apply the edits you reviewed")
            .WithExample("migrate", "--from", "0.4", "--to", "0.5");

        config.AddBranch("compare", compare =>
        {
            compare.SetDescription("Compare evidence in two docs.json files (<OLD> <NEW>), two rules or two source revisions");
            registrations?.Add(new CommandRegistration(["compare"], typeof(CompareCommand)));
            compare.SetDefaultCommand<CompareCommand>();
            compare.AddExample("compare", "accepted/docs.json", "docs/generated/docs.json");
            AddUnder<CompareRevisionsCommand>(compare, ["compare"], "revisions")
                .WithDescription("Replay one pure function or transition in two project directories. "
                    + "Exit 1 for a confirmed difference, 2 for incomplete replay, 0 for agreement on tested inputs. "
                    + "Evidence and approvals do not affect the exit code.")
                .WithExample("compare", "revisions", "./baseline", "./candidate", "Commerce.Orders.Order.Pay");
            AddUnder<ComparePolicyCommand>(compare, ["compare"], "policy")
                .WithDescription("Check a policy across two revisions. Exit 0 for exhaustive success, 1 for a replayed violation, 2 for incomplete evidence.")
                .WithExample("compare", "policy", "./baseline", "./candidate", "Shop.Discount", "--policy", "./policy");
            AddUnder<CompareLimitsCommand>(compare, ["compare"], "limits")
                .WithDescription("Recheck discovered limits from the baseline. Exit 0 if all hold, 1 for a replayed violation, 2 for incomplete or absent evidence.")
                .WithExample("compare", "limits", "./baseline", "./candidate", "Examples.MutationStrengthened.ParcelFee");
            AddUnder<CompareRulesCommand>(compare, ["compare"], "rules")
                .WithDescription("Find an input where two pure functions in one project give different answers. "
                    + "Match parameter names and types in any order. Use the same return type. "
                    + "Exit 0 for sample agreement, 1 for a replayed difference, 2 for an invalid or incomplete comparison.")
                .WithExample("compare", "rules", "Fees.Original", "Fees.Revised");
        });

        AddRoot<ReleaseCommand>("release")
            .WithDescription("Write a record that binds a package of a domain library to the evidence for its exact rules")
            .WithExample("release", "bin/Release/Orders.Domain.1.2.0.nupkg")
            .WithExample("release", "Orders.Domain.1.2.0.nupkg", "--check");

        AddRoot<ExplainCommand>("explain")
            .WithDescription("Print what a diagnostic code means, with an example that raises it and how to correct it")
            .WithExample("explain", "TRULIC3020");

        AddRoot<GuideCommand>("guide")
            .WithDescription("Print a short guide to the language, or one topic of it. It needs no project and no network")
            .WithExample("guide")
            .WithExample("guide", "traps");

        AddRoot<InstructionsCommand>("instructions")
            .WithDescription("Preview project instructions for coding agents")
            .WithExample("instructions")
            .WithExample("instructions", "CLAUDE.md", "--remove");

        AddRoot<LspCommand>("lsp")
            .WithDescription("Start the Trulic language server over stdio");
    }
}

internal sealed class BranchDefaultHelpProvider(ICommandAppSettings settings) : HelpProvider(settings)
{
    public override IEnumerable<IRenderable> GetArguments(ICommandModel model, ICommandInfo? command) =>
        base.GetArguments(model, command is { IsBranch: true, DefaultCommand: { } child } ? child : command);

    public override IEnumerable<IRenderable> GetOptions(ICommandModel model, ICommandInfo? command) =>
        base.GetOptions(model, command is { IsBranch: true, DefaultCommand: { } build } ? build : command);
}
