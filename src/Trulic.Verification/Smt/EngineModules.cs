using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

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
    internal static BoundModule Bind(ModuleDecl module, IReadOnlyList<ModuleDecl>? modules = null) =>
        HirBinder.BindOver(module, Analyze(module, modules));

    /// <summary>As <see cref="Bind"/>, but its typing reads <c>it(…)</c> by the function's name where a name in scope
    /// shadows it, as <see cref="ModuleAnalysis.ReadsShadowedSubjectsByName"/> says. Only the property tiers' claim
    /// readers bind this way; every other engine entry point keeps the function's own rejection handling.</summary>
    internal static BoundModule BindForPropertyClaims(ModuleDecl module, IReadOnlyList<ModuleDecl> modules) =>
        HirBinder.BindOver(module, Analyze(module, modules).ReadingShadowedSubjectsByName());

    private static ModuleAnalysis Analyze(ModuleDecl module, IReadOnlyList<ModuleDecl>? modules)
    {
        if (modules is null)
            return ModuleAnalysis.Build(module);
        var view = TransitionDecoration.Expand(
            [module, .. modules.Where(other => !ReferenceEquals(other, module))], shareWrittenClauses: true);
        return ModuleAnalysis.Build(view[0], view);
    }
}
