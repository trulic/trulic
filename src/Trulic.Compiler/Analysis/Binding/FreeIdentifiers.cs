using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The free identifier names an expression references — a bare identifier, or
/// the HEAD of a qualified / member path (<c>order</c> in <c>order.Amount</c>).
/// One shared, deliberately OVER-APPROXIMATE walk that replaces the per-consumer
/// hand-rolled walkers (<c>GuardReferencesName</c> / <c>ReferencesAnyColumn</c> /
/// <c>TouchesStringColumn</c> / <c>CollectFreeIdentifiers</c>): it traverses
/// every child via <see cref="AstWalk.Children"/> — so a node kind added to the
/// shared traversal is covered here automatically — and ignores binder
/// shadowing (a lambda parameter or arm binder re-using an outer name still
/// counts as a reference). Over-approximation is sound for every consumer:
/// shadow-dropping drops MORE guards (conservative — never a false narrowing),
/// binding-relevance mints MORE consts and asserts MORE inherited checks (at
/// worst an honest Refuse, never a silent pass), and string-column gating
/// refuses MORE (honest).
/// </summary>
internal static class FreeIdentifiers
{
    /// <summary>Collect every referenced head name into <paramref name="into"/>.</summary>
    public static void CollectHeads(AstNode? node, ISet<string> into)
    {
        if (node is null) return;
        switch (node)
        {
            case IdentifierExpr id:
                into.Add(id.Name);
                return;
            case QualifiedIdentifierExpr q:
                if (q.Parts.Count > 0) into.Add(q.Parts[0]);
                return;
        }
        foreach (var child in AstWalk.Children(node))
            CollectHeads(child, into);
    }

    /// <summary>Whether the node references <paramref name="name"/>.</summary>
    public static bool ReferencesName(AstNode? node, string name) =>
        ReferencesAny(node, n => string.Equals(n, name, StringComparison.Ordinal));

    /// <summary>Whether any referenced head name satisfies
    /// <paramref name="predicate"/> (short-circuits).</summary>
    public static bool ReferencesAny(AstNode? node, Func<string, bool> predicate)
    {
        if (node is null) return false;
        switch (node)
        {
            case IdentifierExpr id:
                return predicate(id.Name);
            case QualifiedIdentifierExpr q:
                return q.Parts.Count > 0 && predicate(q.Parts[0]);
        }
        foreach (var child in AstWalk.Children(node))
            if (ReferencesAny(child, predicate)) return true;
        return false;
    }
}
