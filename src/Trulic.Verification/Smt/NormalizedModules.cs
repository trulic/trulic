using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Verification.Smt;

/// <summary>
/// The single place the verification engine normalizes a module before encoding it. The SMT encoder, the
/// conjecture sampler and the VC generators still read the normalized surface tree: union variants qualified
/// as <c>Union.Variants.Case</c>, member calls resolved to the free function they name, <c>self.Field</c>
/// reads, refined-alias <c>.Value</c> unwraps, and the match and table annotations the normalization stamps.
/// Every per-node fact the engine asks about that tree comes from the Typed HIR bound over it
/// (<see cref="Bind"/>), never from analysis side tables. Porting the encoder onto Core IR retires this file.
/// </summary>
internal static class NormalizedModules
{
    /// <summary>Which callee functions emit C#, keyed by module and function, for <see cref="Rewrite"/>.</summary>
    internal static IReadOnlyDictionary<(string Module, string Function), bool> CalleeEmits(IReadOnlyList<ModuleDecl> modules) =>
        ModuleVisibility.BuildCalleeEmits(modules);

    /// <summary><paramref name="module"/> normalized against <paramref name="scope"/>.</summary>
    internal static ModuleDecl Rewrite(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> scope,
        IReadOnlyDictionary<string, ModuleDecl>? lookup = null,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits = null) =>
        UfcsRewriter.RewriteModule(module, allModules: scope, moduleLookup: lookup, calleeEmits: calleeEmits);

    /// <summary><paramref name="replacement"/> normalized against <paramref name="modules"/> with it standing in
    /// for <c>modules[index]</c>.</summary>
    internal static ModuleDecl RewriteInPlaceOf(
        IReadOnlyList<ModuleDecl> modules,
        int index,
        ModuleDecl replacement,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits)
    {
        var (scope, lookup) = UfcsRewriter.BuildSubstitutedScope(modules, index, replacement);
        return Rewrite(replacement, scope, lookup, calleeEmits);
    }

    /// <summary>The Typed HIR of <paramref name="module"/> as it stands, typically already normalized, analyzed
    /// against <paramref name="modules"/> (or alone).</summary>
    internal static BoundModule Bind(ModuleDecl module, IReadOnlyList<ModuleDecl>? modules = null) =>
        HirBinder.BindOver(module, modules is null ? ModuleAnalysis.Build(module) : ModuleAnalysis.Build(module, modules));
}
