using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Verification.Smt;

/// <summary>
/// The typed IR the verification engine reads a module through. The engine walks each module as written and asks the
/// <see cref="BoundModule"/> for every fact the typing decides: what a name or a case pattern resolves to, the function
/// a receiver call or a row's <c>it</c> names, each implicit conversion, the handling of a <c>match</c> over a rejecting
/// call, and the arms a <c>match</c> or the rows of a <c>table</c> take. Its typing reads <c>it(…)</c> by the function's
/// name where a name in scope shadows it, as <see cref="ModuleAnalysis.ReadsShadowedSubjectsByName"/> says.
/// </summary>
internal static class EngineModules
{
    /// <summary>The typed IR of <paramref name="module"/> as it stands, analyzed against <paramref name="modules"/>
    /// (or alone).</summary>
    internal static BoundModule Bind(ModuleDecl module, IReadOnlyList<ModuleDecl>? modules = null) =>
        HirBinder.BindOver(module, (modules is null ? ModuleAnalysis.Build(module) : ModuleAnalysis.Build(module, modules))
            .ReadingShadowedSubjectsByName());
}
