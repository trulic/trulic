using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

/// <summary>
/// The typed IR the verification engine reads a module through. The engine walks each module as written and asks the
/// <see cref="BoundModule"/> for every fact the typing decides: what a name or a case pattern resolves to, the function
/// a receiver call or a row's <c>it</c> names, each implicit conversion, the handling of a <c>match</c> over a rejecting
/// call, and the arms a <c>match</c> or the rows of a <c>table</c> take.
/// </summary>
internal static class EngineModules
{
    /// <summary>The typed IR of <paramref name="module"/> as it stands, analyzed against <paramref name="modules"/>
    /// (or alone).</summary>
    internal static BoundModule Bind(ParsedModule module, IReadOnlyList<ParsedModule>? modules = null) =>
        modules is null ? HirBinder.Bind([module])[0] : HirBinder.Bind(module, modules);

    /// <summary>As <see cref="Bind"/>, but its typing reads <c>it(…)</c> by the function's name where a name in scope
    /// shadows it, as <see cref="ModuleAnalysis.ReadsShadowedSubjectsByName"/> says. Only the property tiers' claim
    /// readers bind this way; every other engine entry point keeps the function's own rejection handling.</summary>
    internal static BoundModule BindForPropertyClaims(ParsedModule module, IReadOnlyList<ParsedModule> modules) =>
        HirBinder.BindOver(module, Analyze(module, modules).ReadingShadowedSubjectsByName());

    /// <summary>As <see cref="BindForPropertyClaims(ParsedModule, IReadOnlyList{ParsedModule})"/>, reusing
    /// <paramref name="analyses"/> so sibling modules share one analysis set and bound cache.</summary>
    internal static BoundModule BindForPropertyClaims(ParsedModule module, ModuleAnalysisSet analyses) =>
        analyses.GetOrAddPropertyClaimBound(module, m => HirBinder.BindOver(m, analyses.GetOrAddPropertyClaimAnalysis(m)));

    private static ModuleAnalysis Analyze(ParsedModule module, IReadOnlyList<ParsedModule>? modules)
    {
        if (modules is null)
            return ModuleAnalysis.Build(module);
        var scope = modules.Any(other => ReferenceEquals(other, module))
            ? modules
            : [module, .. modules];
        return ModuleAnalysis.Build(module, scope);
    }
}
