using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses calls whose required capabilities the enclosing function or
/// transition block does not hold (TRULIC2119). The language reference 4.4
/// states the scope boundary; ContextualCapabilityThreadingTests pins it.
/// <see cref="Binding.CodeRootEnumerator"/> owns evaluated roots and
/// <see cref="ModuleAnalysis.CallCallee"/> resolves the callee.
/// </summary>
public static class CallCapabilityAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            var held = function.Kind == FunctionKind.Contextual
                ? function.Capabilities
                : System.Array.Empty<string>();

            foreach (var root in Binding.CodeRootEnumerator.Enumerate(module, function))
                foreach (var call in Calls(root.Node))
                    Check(function, function.Name, held, call, analysis, diagnostics);
        }

        foreach (var declaration in module.Declarations)
        {
            var host = declaration switch
            {
                ShapeDecl shape => (shape.Name, shape.Fields, shape.Transitions),
                EntityDecl entity => (entity.Name, entity.Fields, entity.Transitions),
                UnionDecl union => (union.Name, Fields: (IReadOnlyList<FieldDecl>)[], union.Transitions),
                _ => default,
            };
            if (host.Transitions is not { } transitions) continue;
            foreach (var root in Binding.CodeRootEnumerator.TransitionRoots(module, host.Name, host.Fields, transitions))
                foreach (var call in Calls(root.Node))
                {
                    // The target head constructs a state variant; only its payload can call a function.
                    if (root.Kind == Binding.CodeRootKind.TransitionTarget && ReferenceEquals(call, root.Node))
                        continue;
                    Check(transitions, $"{host.Name}.{transitions.TargetField}", transitions.Capabilities,
                        call, analysis, diagnostics);
                }
        }

        return diagnostics;
    }

    private static IEnumerable<CallExpr> Calls(AstNode root)
    {
        foreach (var node in Descendants(root))
            if (node is CallExpr call)
                yield return call;
    }

    /// <summary>
    /// The evaluated walk. This rule is an EDGE consumer — does this code reach
    /// a capability-bearing callee — so a pattern position is not a call
    /// position, and <see cref="AstWalk.EvaluatedChildren"/> is what excludes
    /// them. An arm's body, an arm's guard and a table row's result stay in.
    /// </summary>
    private static IEnumerable<AstNode> Descendants(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.EvaluatedChildren(node))
            foreach (var descendant in Descendants(child))
                yield return descendant;
    }

    private static void Check(
        AstNode caller,
        string callerName,
        IReadOnlyList<string> held,
        CallExpr call,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        // One resolution answers both halves, so the name this message carries
        // is the name the index resolved rather than a second reading of the
        // same node.
        if (analysis.CallCallee(call.Target) is not { Capabilities.Count: > 0 } callee)
            return;

        var missing = callee.Capabilities
            .Where(capability => !held.Contains(capability, System.StringComparer.Ordinal))
            .ToList();
        if (missing.Count == 0)
            return;

        var function = caller as FunctionDecl;
        var subject = function is not null ? $"Function '{callerName}' calls" : $"Transitions on '{callerName}' call";
        var holder = function is not null ? HolderClause(function)
            : held.Count == 0 ? "The block declares no capability."
            : $"The block declares `using [{string.Join(", ", held)}]`.";

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.CallerLacksCalleeCapability,
            $"{subject} contextual function '{callee.Name}', which requires "
            + $"{(missing.Count == 1 ? "capability " : "capabilities ")}{Quoted(missing)}. "
            + holder,
            DiagnosticSeverity.Error,
            call.Location)
        {
            Help = function is not null ? Remedy(function, missing)
                : $"Add {Quoted(missing)} to the `using [...]` clause of '{callerName}', or call a "
                + "function that requires no capability.",
        });
    }

    /// <summary>A quoted, comma-joined list, the last two joined by "and".</summary>
    private static string Quoted(IReadOnlyList<string> names)
    {
        var quoted = names.Select(name => $"'{name}'").ToList();
        return quoted.Count == 1
            ? quoted[0]
            : string.Join(", ", quoted.Take(quoted.Count - 1)) + " and " + quoted[quoted.Count - 1];
    }

    /// <summary>
    /// What the caller holds, in the caller's own spelling. A
    /// <c>contextual</c> function may declare no capability at all, and it has
    /// no <c>using [...]</c> clause to name when it does not.
    /// </summary>
    private static string HolderClause(FunctionDecl caller) => caller.Kind switch
    {
        FunctionKind.Extern => "An extern function holds no capability.",
        FunctionKind.Contextual when caller.Capabilities.Count == 0 =>
            $"'{caller.Name}' is contextual and declares no capability.",
        FunctionKind.Contextual =>
            $"'{caller.Name}' declares `using [{string.Join(", ", caller.Capabilities)}]`.",
        _ => "A pure function holds no capability.",
    };

    /// <summary>
    /// The remedy, per caller kind. An <c>extern</c> gets a different one on
    /// purpose: turning it <c>contextual</c> would take away the host
    /// implementation its declaration exists for (ADR-0005), so the remedy stops
    /// at the call.
    /// </summary>
    private static string Remedy(FunctionDecl caller, IReadOnlyList<string> missing) => caller.Kind switch
    {
        FunctionKind.Extern =>
            "Call a function that requires no capability. An extern function cannot declare "
            + "one without losing its host implementation.",
        FunctionKind.Contextual =>
            $"Add {Quoted(missing)} to the `using [...]` clause of '{caller.Name}', or call a "
            + "function that requires no capability.",
        _ =>
            $"Declare '{caller.Name}' as `contextual` with `using [{string.Join(", ", missing)}]`, "
            + "or call a function that requires no capability.",
    };
}
