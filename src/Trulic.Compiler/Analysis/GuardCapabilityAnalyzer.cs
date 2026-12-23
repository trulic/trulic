using System.Collections.Generic;
using System.Collections.Immutable;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class GuardCapabilityAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ParsedModule module)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        return Analyze(HirBinder.Bind([module])[0]);
    }

    internal static IReadOnlyList<Diagnostic> Analyze(BoundModule hir)
    {
        if (hir is null) throw new System.ArgumentNullException(nameof(hir));

        var diagnostics = new List<Diagnostic>();
        foreach (var decl in hir.TargetDeclarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl func:
                    CheckScope(func.Capabilities, FunctionRoots(func), diagnostics);
                    break;
                case BoundRecordDecl record when record.Transitions is { } transitions:
                    CheckScope(EffectiveCapabilities(transitions), TransitionRoots(transitions), diagnostics);
                    break;
                case BoundUnionDecl union when union.Transitions is { } transitions:
                    CheckScope(EffectiveCapabilities(transitions), TransitionRoots(transitions), diagnostics);
                    break;
            }
        }
        return diagnostics;
    }

    private static ImmutableArray<string> EffectiveCapabilities(BoundTransitions transitions) =>
        transitions.CapabilitiesInForce.Length > 0 ? transitions.CapabilitiesInForce : transitions.Capabilities;

    private static IEnumerable<BoundNode> FunctionRoots(BoundFunctionDecl func)
    {
        if (func.Body is not null)
            yield return func.Body;
        foreach (var check in func.Checks)
        {
            yield return check.Condition;
            yield return check.Rejects;
        }
    }

    private static IEnumerable<BoundNode> TransitionRoots(BoundTransitions transitions)
    {
        foreach (var entry in transitions.Entries)
        {
            if (entry.OtherwiseRejects is { } otherwise)
                yield return otherwise;
            foreach (var arrow in entry.Arrows)
            {
                if (!arrow.Inherited && arrow.Target is { } target)
                    yield return target;
                if (arrow.Guard is { } guard)
                    yield return guard;
                foreach (var check in arrow.Checks)
                {
                    yield return check.Condition;
                    yield return check.Rejects;
                }
                foreach (var value in arrow.Events) yield return value;
                foreach (var update in arrow.Updates)
                    yield return update;
            }
        }
        foreach (var lent in transitions.Lent)
        {
            if (lent.Clauses is not { } clauses) continue;
            foreach (var check in clauses.Checks)
            {
                yield return check.Condition;
                yield return check.Rejects;
            }
            foreach (var value in clauses.Events) yield return value;
            foreach (var update in clauses.Updates)
                yield return update;
        }
    }

    private static void CheckScope(
        ImmutableArray<string> capabilities, IEnumerable<BoundNode> roots, List<Diagnostic> diagnostics)
    {
        if (capabilities.Length == 0)
            return;

        foreach (var root in roots)
        {
            foreach (var node in HirWalk.DescendantsAndSelf(root))
            {
                if (node is not BoundMatch match) continue;
                foreach (var arm in match.Arms)
                {
                    if (arm.Guard is not { } guard) continue;
                    foreach (var inside in HirWalk.EvaluatedDescendantsAndSelf(guard))
                    {
                        var read = inside switch
                        {
                            BoundCapabilityReference cap => cap.Name,
                            BoundPath { Parts.Length: > 0, Head: BoundCapabilitySymbol } path => path.Parts[0],
                            _ => null,
                        };
                        if (read is null) continue;
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.GuardCapabilityAccess,
                            $"Capability '{read}' is accessed inside a match guard; " +
                            "capabilities are not allowed in guards so arm order stays a specification " +
                            "detail and guards stay reorderable. Bind it in a `let` before the match, " +
                            $"outside the guard (let {Suggest(read)} = {read}), and " +
                            "reference the binding in the guard.",
                            DiagnosticSeverity.Error,
                            inside.Location));
                    }
                }
            }
        }
    }

    private static string Suggest(string capability) =>
        capability.Length == 0
            ? capability
            : char.ToLowerInvariant(capability[0]) + capability.Substring(1);
}
