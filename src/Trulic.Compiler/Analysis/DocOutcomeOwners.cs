using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

public sealed record DocOutcomeOwner(string Target, string Declaration, string Kind, int Cc, SourceLocation Location);

public static class DocOutcomeOwners
{
    /// <summary>
    /// The outcome owners of <paramref name="module"/>, each with the
    /// cyclomatic complexity of its code in that tree. Only the rewritten
    /// tree carries what <see cref="MatchArmSubsumption.LiveArms(MatchExpr, ModuleAnalysis)"/>
    /// reads to drop an arm after a Boolean pair or a numeric cover, so a
    /// caller that reports a complexity passes a module of
    /// <see cref="AnalysisResult.Analyses"/> or reads <see cref="Complexities"/>.
    /// </summary>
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

    /// <summary>
    /// The cyclomatic complexity of every outcome owner <paramref name="analysis"/>
    /// analyzed, by target, measured on the rewritten modules it holds: the
    /// arms and rows the emitter keeps (§6.6.2).
    /// </summary>
    internal static IReadOnlyDictionary<string, int> Complexities(AnalysisResult analysis)
    {
        var analyses = analysis.Analyses
            ?? throw new System.InvalidOperationException("the analysis holds no rewritten modules");
        var complexities = new Dictionary<string, int>(System.StringComparer.Ordinal);
        foreach (var module in analyses.Modules)
            foreach (var owner in Of(module, analyses.For(module)))
                complexities[owner.Target] = owner.Cc;
        return complexities;
    }

    /// <summary>The complexity of <paramref name="target"/> in <paramref name="complexities"/>,
    /// which must hold every owner the written modules declare.</summary>
    internal static int ComplexityOf(IReadOnlyDictionary<string, int> complexities, string target) =>
        complexities.TryGetValue(target, out var cc) ? cc
            : throw new System.InvalidOperationException($"the rewritten modules declare no outcome owner '{target}'");
}
