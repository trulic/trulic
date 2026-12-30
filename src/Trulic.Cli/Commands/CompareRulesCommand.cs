using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Cli.Inspection;
using Trulic.Compiler.Hir;
using Trulic.Verification;
using Trulic.Verification.ExplorationPolicy;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Cli.Commands;

public sealed class CompareRulesCommand : Command<CompareRulesCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<LEFT>"), Description("The first pure function, such as Fees.Original")]
        public required string Left { get; init; }

        [CommandArgument(1, "<RIGHT>"), Description("The second pure function, such as Fees.Revised")]
        public required string Right { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        try
        {
            if (context.Remaining.Parsed.Count != 0 || context.Remaining.Raw.Count != 0)
                return InvalidArguments();
            if (CommandInput.FindSystem(out _) is not { } root) return (int)RuleComparison.Incomplete;
            if (root.HasErrors) return Incomplete(CommandInput.ErrorCause(root));
            var runs = (root.IsWorkspace ? root.Members : [root])
                .Select(p => SourceMap.Analyze(root, p, cancellationToken)).ToArray();
            var (run, left) = Select(settings.Left);
            var (other, right) = Select(settings.Right);
            if (!ReferenceEquals(run, other)) return Incomplete("Choose two functions from the same project.");
            var result = CompareRules(run, left, right, cancellationToken);
            if (result.Question is { } question)
            {
                AnsiConsole.WriteLine("Difference confirmed by replay.");
                if (question.OriginalInput is { } original) AnsiConsole.WriteLine("Original input: " + original);
                AnsiConsole.WriteLine("Input: " + question.Input);
                Write(question.Left);
                Write(question.Right);
                AnsiConsole.WriteLine("What should the rule do for this input?");
            }
            else if (result.Status == RuleComparison.SampleAgreement)
                AnsiConsole.WriteLine($"Distinct inputs with the same answer: {result.Agreed}. This does not prove equivalence.");
            else return Incomplete(result.Agreed == 0 ? result.Reason!
                : $"{result.Reason} Distinct inputs with the same answer: {result.Agreed}.");
            return (int)result.Status;

            (VerifyRun, ComparedRule) Select(string name)
            {
                var matches = (from project in runs
                               from module in project.Analysis!.Hir
                               where !project.ReferenceModules.Contains(module.Name)
                               from function in module.DeclarationsOf<BoundFunctionDecl>()
                               where !function.Synthesized && module.Name + "." + function.Name == name
                               select (project, new ComparedRule(module, function))).ToList();
                if (matches.Count != 1)
                    throw new InvalidDataException($"Choose one function named {name}. Run 'trulic map' to list functions.");
                return matches[0];
            }
        }
        catch (InvalidDataException ex) { return Incomplete(ex.Message); }
        catch (OperationCanceledException) { return Incomplete("Cancelled."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Incomplete("Cannot read the project.");
        }
    }

    private static void Write(PolicyQuestions.Answer answer) =>
        AnsiConsole.WriteLine($"{answer.Rule} {(answer.Rejected ? "rejects" : "returns")} {answer.Value}");

    internal static int InvalidArguments()
    {
        AnsiConsole.WriteLine("Invalid arguments. See trulic compare rules --help.");
        return (int)RuleComparison.Incomplete;
    }

    internal static int Incomplete(string reason)
    {
        AnsiConsole.WriteLine("Comparison incomplete. " + reason);
        return (int)RuleComparison.Incomplete;
    }
}
