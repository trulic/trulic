using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

public sealed record DocOutcomeOwner(string Target, string Declaration, string Kind, int Cc, SourceLocation Location);

public static class DocOutcomeOwners
{
    internal static IEnumerable<DocOutcomeOwner> Of(BoundModule hir)
    {
        foreach (var owner in BoundCheckOwner.Of(hir).Where(owner => owner.Evaluates || owner.Checks.Length > 0))
            yield return new(owner.Target, CheckOwners.DeclarationTarget(owner.Target), owner.IsCheckedType ? "check" : "function",
                CyclomaticComplexity.Of(owner, hir.Analysis), owner.Location);
        foreach (var owner in BoundTransitionOwner.Of(hir))
            yield return new(owner.Target, owner.Host, owner.Facts is not null ? "facts" : "transition",
                owner.Complexity(hir.Analysis), owner.Lent?.Location ?? owner.Command?.Location ?? owner.Facts!.Location);
    }

    internal static IEnumerable<DocOutcomeOwner> Of(ModuleDecl module, ModuleAnalysis analysis) =>
        Of(HirBinder.BindOver(module, analysis));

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
