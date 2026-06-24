using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Resolves the typed error channel of an input-binding facade (#414/#415
/// follow-up). A facade accepts host primitives, validates alias-typed
/// parameters, and delegates to a Trulic function. When that function
/// <c>rejects</c> a domain union <c>U</c>, the facade returns
/// <c>Result&lt;T, U&gt;</c> rather than erasing the channel to <c>object</c>:
/// a validation failure is reported as an injected <c>InvalidInput</c> variant
/// of <c>U</c> (mirroring the transition <c>InvalidState</c> injection), and a
/// domain rejection forwards the function's own <c>U</c> value.
/// </summary>
internal static class FacadeRejections
{
    /// <summary>The variant injected into a facade-rejection union to carry an
    /// input-validation failure (the offending parameter name).</summary>
    internal const string InjectedVariantName = "InvalidInput";

    /// <summary>Every domain error union that is the rejection type of a
    /// facade method which emits input validation, across
    /// <paramref name="modules"/>. These unions gain an injected
    /// <c>InvalidInput</c> variant.</summary>
    internal static HashSet<string> CollectUnions(IEnumerable<ModuleDecl> modules)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in modules)
            CollectModule(
                m.Declarations.OfType<TypeAliasDecl>(),
                m.Declarations.OfType<FunctionDecl>(),
                result);
        return result;
    }

    /// <summary>As <see cref="CollectUnions(IEnumerable{ModuleDecl})"/>, over a
    /// per-declaration set tagged with its declaring module — used by analyzers
    /// that hold a symbol table rather than the module list. Facade validation
    /// is intra-module (the facade emitter only sees its own module's aliases),
    /// so resolution is grouped by declaring module.</summary>
    internal static HashSet<string> CollectUnions(
        IEnumerable<(string Module, AstNode Declaration)> declarations)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in declarations.GroupBy(d => d.Module, StringComparer.Ordinal))
            CollectModule(
                group.Select(d => d.Declaration).OfType<TypeAliasDecl>(),
                group.Select(d => d.Declaration).OfType<FunctionDecl>(),
                result);
        return result;
    }

    private static void CollectModule(
        IEnumerable<TypeAliasDecl> aliases,
        IEnumerable<FunctionDecl> functions,
        HashSet<string> result)
    {
        // Aliases whose validation the facade actually emits (those with checks).
        var validating = new HashSet<string>(
            aliases.Where(a => a.Checks.Count > 0).Select(a => a.Name),
            StringComparer.Ordinal);
        if (validating.Count == 0)
            return;

        foreach (var f in functions)
            if (f.Kind != FunctionKind.Extern
                && f.Rejects is not null
                && f.Params.Any(p => validating.Contains(p.Type.Name)))
                result.Add(f.Rejects.Name);
    }
}
