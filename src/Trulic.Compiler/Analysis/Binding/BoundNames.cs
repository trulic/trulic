using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Every value name a module BINDS anywhere.
/// <para>
/// This walk knows <b>no binder kinds of its own</b>, by design. Roots come
/// from <see cref="ExpressionRootEnumerator"/> and interior binders from
/// <see cref="BoundSites.BindersUnder"/> — the single owner of let-shadowing,
/// lambda parameters, match-arm payload bindings and table-row bindings. A new
/// binder kind is picked up here the moment <see cref="BoundSites"/> threads
/// it, with nothing to keep in step; the walker convergence gate
/// (<c>BindingWalkConvergenceTests</c>) is what keeps that guarantee.
/// </para>
/// <para>
/// The roots are <see cref="ExpressionRootEnumerator"/>'s, NOT
/// <see cref="CodeRootEnumerator"/>'s. The question here is "what does the
/// module bind in the text an emitter will lower", and that includes
/// <c>verify</c> rows, which <c>ManifestEmitter</c> lowers through the very
/// <c>ExpressionEmitter</c> that consumes this answer. Reading VC roots instead
/// makes a <c>match</c> binder inside a verify input invisible, and the strip
/// below then mangles the row into a constant.
/// </para>
/// <para>
/// The result is deliberately OVER-APPROXIMATE — module-wide rather than
/// per-position — in the same spirit as <see cref="FreeIdentifiers"/>. Its one
/// consumer, the emitter's import-qualifier strip (#593), asks "could this
/// dotted name's head be a value rather than a module qualifier?", where a
/// wrong NO silently re-binds a reference and a wrong YES only declines the
/// strip, leaving the qualified form to fail loudly at the host compiler.
/// Over-approximating is therefore the only safe direction.
/// </para>
/// </summary>
internal static class BoundNames
{
    /// <summary>The names <paramref name="module"/> binds. Ordinal comparison —
    /// Trulic identifiers are case-sensitive. <paramref name="modules"/> is the
    /// set the module is read in (its import closure), so a name a fact's head
    /// or a source binds over a union the module imports is in the set as one
    /// over its own union is (#744): the roots' scopes name a pattern's
    /// binders by the union they match. It widens nothing else: fields and
    /// interior binders are the module's own either way.</summary>
    public static ISet<string> OfModule(ModuleDecl module, IEnumerable<ModuleDecl>? modules = null)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        // Fields are bindings whether or not their owner carries any expression:
        // a shape with no `check` and no transitions has no root at all, yet its
        // fields still root member paths in a manifest verify predicate.
        foreach (var decl in module.Declarations)
        {
            var fields = decl switch
            {
                ShapeDecl s => s.Fields,
                EntityDecl e => e.Fields,
                _ => null,
            };
            if (fields is null) continue;
            foreach (var field in fields)
                names.Add(field.Name);
        }

        // The binder sink is SYNTACTIC (see BoundSites.BindersUnder), so the
        // names it reports do not depend on anything the analysis resolves —
        // the module's own declarations are enough. The roots' scopes are
        // another matter: a transition pattern's binders are named by the
        // union the pattern matches, which may be imported, so the roots are
        // read over the module set the caller holds.
        // BinderTierIndependenceTests holds the module-wide binder answer
        // across the lower and full tiers.
        var analysis = ModuleAnalysis.BuildWithoutCallReturnTypes(module, [module]);

        foreach (var root in ExpressionRootEnumerator.Enumerate(module, modules?.ToArray()))
        {
            foreach (var bound in root.Scope.Keys)
                names.Add(bound);
            foreach (var bound in BoundSites.BindersUnder(root.Node, root.Scope, analysis))
                names.Add(bound);
        }

        return names;
    }
}
