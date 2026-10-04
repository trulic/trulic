using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Forbids capability access (<c>Moment</c>, <c>CauseId</c>) inside a
/// <c>match</c> arm's <c>when</c> guard (#377, TRULIC2085).
///
/// <para>The ratified pattern-matching semantics make arm order a specification
/// detail — arms evaluate top-down, first match wins — which is sound only while
/// a guard is a pure function of already-bound values. A capability read inside a
/// guard would make arm order observable (each read could yield a different
/// value), so it is refused: bind the capability in the function body first
/// (<c>let now = Moment;</c>) and reference the binding in the guard. Forbid-all
/// for v1 — there is no constant-capability carve-out.</para>
///
/// <para>Scoped to the two scopes where a capability is actually in scope: a
/// bodied function's <c>using [...]</c> list and a transition block's. A
/// <c>Moment</c> reference anywhere else is an undefined symbol reported by the
/// reference analyzer, not a capability-in-guard violation.</para>
/// </summary>
public static class GuardCapabilityAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();

        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl func:
                    CheckScope(func.Capabilities, FunctionRoots(func), diagnostics);
                    break;
                case ShapeDecl shape when shape.Transitions is not null:
                    CheckScope(shape.Transitions.Capabilities, TransitionRoots(shape.Transitions), diagnostics);
                    break;
                case EntityDecl entity when entity.Transitions is not null:
                    CheckScope(entity.Transitions.Capabilities, TransitionRoots(entity.Transitions), diagnostics);
                    break;
            }
        }

        return diagnostics;
    }

    private static IEnumerable<AstNode> FunctionRoots(FunctionDecl func)
    {
        if (func.Body is not null)
            yield return func.Body;
        foreach (var check in func.Checks)
        {
            yield return check.Condition;
            yield return check.RejectsExpr;
        }
    }

    private static IEnumerable<AstNode> TransitionRoots(TransitionsBlock transitions)
    {
        foreach (var entry in transitions.Entries)
            foreach (var arrow in entry.Arrows)
            {
                yield return arrow.TargetVariant;
                foreach (var check in arrow.Checks)
                {
                    yield return check.Condition;
                    yield return check.RejectsExpr;
                }
                foreach (var update in arrow.WithUpdates)
                    yield return update;
            }
    }

    private static void CheckScope(
        IReadOnlyList<string> capabilities, IEnumerable<AstNode> roots, List<Diagnostic> diagnostics)
    {
        if (capabilities.Count == 0)
            return;

        var capSet = new HashSet<string>(capabilities, System.StringComparer.Ordinal);
        foreach (var root in roots)
            foreach (var match in FindMatches(root))
                foreach (var arm in match.Arms)
                {
                    if (arm.Guard is null)
                        continue;
                    foreach (var access in CapabilityAccesses(arm.Guard, capSet))
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.GuardCapabilityAccess,
                            $"Capability '{access.Name}' is accessed inside a match guard; " +
                            "capabilities are forbidden in guards so arm order stays a specification " +
                            "detail and guards stay reorderable. Bind it in a `let` before the match, " +
                            $"outside the guard (let {Suggest(access.Name)} = {access.Name};), and " +
                            "reference the binding in the guard.",
                            DiagnosticSeverity.Error,
                            access.Location));
                }
    }

    /// <summary>A lowercase-initial binding suggestion for the capability.</summary>
    private static string Suggest(string capability) =>
        capability.Length == 0
            ? capability
            : char.ToLowerInvariant(capability[0]) + capability.Substring(1);

    /// <summary>
    /// Every reference to a capability within a guard expression. The read is
    /// the HEAD of a reference: <c>Moment</c> alone, <c>Moment.in(zone)</c>
    /// over an identifier, and <c>CauseId.text</c>, which the parser spells as
    /// one dotted name. <see cref="Binding.FreeIdentifiers.HeadReferences"/>
    /// answers all three.
    /// </summary>
    private static IEnumerable<(string Name, SourceLocation Location)> CapabilityAccesses(
        AstNode guard, HashSet<string> capSet)
    {
        foreach (var (head, site) in Binding.FreeIdentifiers.HeadReferences(guard))
            if (capSet.Contains(head))
                yield return (head, site.Location);
    }

    private static IEnumerable<AstNode> Descendants(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
            foreach (var d in Descendants(child))
                yield return d;
    }

    private static IEnumerable<MatchExpr> FindMatches(AstNode root)
    {
        foreach (var node in Descendants(root))
            if (node is MatchExpr match)
                yield return match;
    }
}
