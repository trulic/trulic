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
        // The binder's per-site scope says whether a guard's head is the
        // capability or a binder spelled like it; its answer is syntactic.
        var analysis = new System.Lazy<ModuleAnalysis>(
            () => ModuleAnalysis.BuildWithoutCallReturnTypes(module, [module]));

        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl func:
                    CheckScope(func.Capabilities, FunctionRoots(func), analysis, diagnostics);
                    break;
                case ShapeDecl shape when shape.Transitions is not null:
                    CheckScope(shape.Transitions.Capabilities, TransitionRoots(shape.Transitions), analysis, diagnostics);
                    break;
                case EntityDecl entity when entity.Transitions is not null:
                    CheckScope(entity.Transitions.Capabilities, TransitionRoots(entity.Transitions), analysis, diagnostics);
                    break;
                case UnionDecl union when union.Transitions is not null:
                    CheckScope(union.Transitions.Capabilities, TransitionRoots(union.Transitions), analysis, diagnostics);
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
        {
            if (entry.OtherwiseRejects is { } otherwise)
                yield return otherwise;
            foreach (var arrow in entry.Arrows)
            {
                if (!arrow.Inherited && arrow.TargetVariant is { } target)
                    yield return target;
                if (arrow.Guard is { } guard)
                    yield return guard;
                foreach (var check in arrow.Checks)
                {
                    yield return check.Condition;
                    yield return check.RejectsExpr;
                }
                foreach (var update in arrow.WithUpdates)
                    yield return update;
            }
        }
    }

    private static void CheckScope(
        IReadOnlyList<string> capabilities, IEnumerable<AstNode> roots,
        System.Lazy<ModuleAnalysis> analysis, List<Diagnostic> diagnostics)
    {
        if (capabilities.Count == 0)
            return;

        foreach (var root in roots)
        {
            if (root is null) continue;
            // The reference nodes that sit in a `when` guard, by kind and
            // position: the binder may rebuild a root that reads `self`.
            var inGuards = new HashSet<(string, SourceLocation)>();
            foreach (var match in FindMatches(root))
                foreach (var arm in match.Arms)
                    if (arm.Guard is not null)
                        foreach (var node in Descendants(arm.Guard))
                            inGuards.Add((node.GetType().Name, node.Location));
            if (inGuards.Count == 0) continue;

            foreach (var (name, site) in Binding.CapabilityReads.Under(root, capabilities, analysis.Value))
            {
                if (!inGuards.Contains((site.GetType().Name, site.Location)))
                    continue;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.GuardCapabilityAccess,
                    $"Capability '{name}' is accessed inside a match guard; " +
                    "capabilities are not allowed in guards so arm order stays a specification " +
                    "detail and guards stay reorderable. Bind it in a `let` before the match, " +
                    $"outside the guard (let {Suggest(name)} = {name};), and " +
                    "reference the binding in the guard.",
                    DiagnosticSeverity.Error,
                    site.Location));
            }
        }
    }

    /// <summary>A lowercase-initial binding suggestion for the capability.</summary>
    private static string Suggest(string capability) =>
        capability.Length == 0
            ? capability
            : char.ToLowerInvariant(capability[0]) + capability.Substring(1);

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
