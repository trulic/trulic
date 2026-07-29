using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Every value name a module BINDS anywhere: the root scopes
/// <see cref="CodeRootEnumerator"/> reports (parameters, shape / entity fields,
/// transition-entry parameters, <c>value</c>, <c>state</c>, a projection
/// handler's event binding) plus the interior binders reached through
/// <see cref="AstWalk.Children"/> (<c>let</c> locals, lambda parameters, match
/// and decision-table pattern binders).
/// <para>
/// Deliberately OVER-APPROXIMATE, in the same spirit as
/// <see cref="FreeIdentifiers"/>: pattern heads are collected wholesale, and
/// scoping is flattened to the module rather than tracked per position. The one
/// consumer — the emitter's import-qualifier strip (#593) — uses this to answer
/// "could this dotted name's head be a value rather than a module qualifier?",
/// where a wrong NO is a silently mis-bound reference and a wrong YES only
/// declines an optimisation. Over-approximating is therefore the safe
/// direction, and a name that is both bound and an import qualifier is refused
/// rather than guessed.
/// </para>
/// </summary>
internal static class BoundNames
{
    /// <summary>The names <paramref name="module"/> binds. Ordinal comparison —
    /// Trulic identifiers are case-sensitive.</summary>
    public static ISet<string> OfModule(ModuleDecl module)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        // Fields are bindings whether or not their owner lowers a code root: a
        // shape with no `check` and no transitions has no root, yet its fields
        // still root member paths in a verify predicate the manifest emits.
        // Asking the declaration is not re-deriving scope — it is the same
        // fact CodeRootEnumerator.FieldScope reads, just not gated on a root
        // existing.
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

        foreach (var root in CodeRootEnumerator.Enumerate(module))
        {
            foreach (var bound in root.Scope.Keys)
                names.Add(bound);
            CollectInteriorBinders(root.Node, names);
        }
        return names;
    }

    /// <summary>
    /// Binders introduced INSIDE a code root. Rides
    /// <see cref="AstWalk.Children"/> so a new child-bearing node kind is
    /// covered here the moment it is added to the shared traversal — the same
    /// contract the binder walk itself relies on.
    /// </summary>
    private static void CollectInteriorBinders(AstNode? node, ISet<string> into)
    {
        if (node is null) return;
        switch (node)
        {
            case LetStatement let:
                into.Add(let.Name);
                break;
            case LambdaExpr lambda:
                into.Add(lambda.Parameter);
                break;
            case MatchExpr match:
                // A pattern's payload binders are identifiers inside it; the
                // over-approximate head walk also picks up the variant name,
                // which only makes the answer more conservative.
                foreach (var arm in match.Arms)
                    FreeIdentifiers.CollectHeads(arm.Pattern, into);
                break;
            case TableExpr table:
                foreach (var row in table.Rows)
                    foreach (var pattern in row.Patterns)
                        FreeIdentifiers.CollectHeads(pattern, into);
                break;
        }

        foreach (var child in AstWalk.Children(node))
            CollectInteriorBinders(child, into);
    }
}
