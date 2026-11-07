using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

public sealed record DocOutcomeOwner(string Target, string Declaration, string Kind, int Cc, SourceLocation Location);

public static class DocOutcomeOwners
{
    public static IEnumerable<DocOutcomeOwner> Of(ModuleDecl module) =>
        Of(module, ModuleAnalysis.Build(module));

    internal static IEnumerable<DocOutcomeOwner> Of(ModuleDecl module, ModuleAnalysis? analysis)
    {
        foreach (var function in CheckOwners.Functions(module).Where(function => function.Body is not null || function.Checks.Count > 0))
        {
            var target = CheckOwners.Target(module, function);
            yield return new(target, CheckOwners.DeclarationTarget(target), function.IsCheckOwnerProjection ? "check" : "function",
                CyclomaticComplexity.Of(function, analysis), function.Location);
        }
        foreach (var owner in TransitionOwners.Of(module))
            yield return new(owner.Target, owner.Host, owner.Command is null ? "facts" : "transition", owner.CyclomaticComplexity, owner.Command?.Location ?? owner.Facts!.Location);
    }
}
