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

    /// <summary>
    /// <see cref="CollectHeads"/> restricted to names the node EVALUATES:
    /// the same walk over <see cref="AstWalk.EvaluatedChildren"/>, so
    /// <c>match</c> arm patterns and <c>table</c> row patterns are excluded.
    /// <para>
    /// A pattern is a binder, not a read. <c>Active(Level) =&gt; true</c>
    /// mentions <c>Level</c> but evaluates nothing named <c>Level</c>, so a
    /// consumer asking "which values does this expression read" must not see
    /// it. Ask this — not <see cref="CollectHeads"/> — whenever the answer
    /// feeds a decision about the emitted code's DATA DEPENDENCIES (where a
    /// value must already be in scope, which locals to gate on); ask
    /// <see cref="CollectHeads"/> when the question is the over-approximate
    /// "is this name mentioned anywhere", where counting a binder is the
    /// conservative side.
    /// </para>
    /// </summary>
    public static void CollectEvaluatedHeads(AstNode? node, ISet<string> into)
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
        foreach (var child in AstWalk.EvaluatedChildren(node))
            CollectEvaluatedHeads(child, into);
    }

    /// <summary>
    /// Each referenced head with the node that spells it: an identifier, or the
    /// qualified name whose first segment it is. The walk is the one
    /// <see cref="CollectHeads"/> takes, for a consumer that reports at the
    /// reference.
    /// </summary>
    public static IEnumerable<(string Head, AstNode Site)> HeadReferences(AstNode? node)
    {
        if (node is null) yield break;
        switch (node)
        {
            case IdentifierExpr id:
                yield return (id.Name, id);
                yield break;
            case QualifiedIdentifierExpr q:
                if (q.Parts.Count > 0) yield return (q.Parts[0], q);
                yield break;
        }
        foreach (var child in AstWalk.Children(node))
            foreach (var reference in HeadReferences(child))
                yield return reference;
    }

    /// <summary>Whether the node references <paramref name="name"/>.</summary>
    public static bool ReferencesName(AstNode? node, string name) =>
        ReferencesAny(node, n => string.Equals(n, name, StringComparison.Ordinal));

    /// <summary>
    /// Whether <paramref name="node"/> references <paramref name="name"/> anywhere
    /// OUTSIDE the subtree rooted at <paramref name="excluded"/> (compared by
    /// reference, so the excluded node must be one the walk actually reaches).
    /// <para>
    /// This is the query a consumer needs to ask "could something I cannot see
    /// have narrowed this value?" — <see cref="BoundSites"/> records the
    /// narrowing it can attribute LEXICALLY, and a value constrained by an
    /// early-exit guard clause (<c>if (n &lt;= 5) { return … }</c>) carries no
    /// recorded guard at the statements that follow it, even though they run
    /// only under its negation. A consumer that answers over such a value
    /// without seeing the narrowing reasons over a domain wider than the real
    /// one. Over-approximate on purpose: any mention counts, narrowing or not.
    /// </para>
    /// </summary>
    public static bool ReferencesNameOutside(AstNode? node, AstNode excluded, string name)
    {
        if (node is null || ReferenceEquals(node, excluded)) return false;
        switch (node)
        {
            case IdentifierExpr id:
                return string.Equals(id.Name, name, StringComparison.Ordinal);
            case QualifiedIdentifierExpr q:
                return q.Parts.Count > 0 && string.Equals(q.Parts[0], name, StringComparison.Ordinal);
        }
        foreach (var child in AstWalk.Children(node))
            if (ReferencesNameOutside(child, excluded, name)) return true;
        return false;
    }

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
