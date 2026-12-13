using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public sealed record DocOutcomeOwner(string Target, string Declaration, string Kind, int Cc, SourceLocation Location);

public static class DocOutcomeOwners
{
    internal static IEnumerable<DocOutcomeOwner> Of(ModuleDecl module, ModuleAnalysis analysis)
    {
        foreach (var function in CheckOwners.Functions(module).Where(function => function.Body is not null || function.Checks.Count > 0))
        {
            var target = CheckOwners.Target(module, function);
            yield return new(target, CheckOwners.DeclarationTarget(target), function.IsCheckOwnerProjection ? "check" : "function",
                CyclomaticComplexity.Of(function, analysis), function.Location);
        }
        foreach (var owner in TransitionOwners.Of(module))
            yield return new(owner.Target, owner.Host, owner.Command is null ? "facts" : "transition", owner.Complexity(analysis), owner.Command?.Location ?? owner.Facts!.Location);
    }

    internal static IReadOnlyDictionary<string, int> Complexities(AnalysisResult analysis)
    {
        var analyses = analysis.Analyses
            ?? throw new System.InvalidOperationException("the analysis holds no module analyses");
        var complexities = new Dictionary<string, int>(System.StringComparer.Ordinal);
        foreach (var module in analyses.Modules)
            foreach (var owner in Of(module, analyses.For(module)))
                complexities[owner.Target] = owner.Cc;
        return complexities;
    }

    internal static int ComplexityOf(IReadOnlyDictionary<string, int> complexities, string target) =>
        complexities.TryGetValue(target, out var cc) ? cc
            : throw new System.InvalidOperationException($"the analyzed modules declare no outcome owner '{target}'");
}
