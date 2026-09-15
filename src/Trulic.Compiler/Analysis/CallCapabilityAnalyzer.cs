using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a call whose <c>contextual</c> callee declares a capability the
/// CALLING FUNCTION does not hold (TRULIC2119, #655's last paragraph and #657).
/// <c>docs/language-reference.md</c> §4.4 states the rule and where it stops;
/// this is the code that holds it.
/// <para>
/// SCOPE. The rule reaches a call in a FUNCTION — the roots
/// <see cref="Binding.CodeRootEnumerator"/> gives THAT DECLARATION, which
/// <c>FunctionEmitter</c> lowers into one emitted method under one capability
/// scope, because that emitter is the only site that calls
/// <c>ExpressionEmitter.SetCapabilityContext</c>. The caller is the
/// declaration node, never its name: a shape, an entity and a refined alias
/// may each carry a function's fully-qualified spelling, and their roots stay
/// their own. A projection may not — it takes the function namespace, so a
/// same-named function is <c>TRULIC2003</c> before this rule runs.
/// </para>
/// <para>
/// The enumerator owns the roots the VERIFICATION tier walks, not the root
/// list of <c>FunctionEmitter</c>. Its function arm and that emitter's lowered
/// positions coincide today, and no gate holds them together, so a position
/// the emitter grows and the enumerator does not carry would go unread here.
/// </para>
/// <para>
/// Every OTHER place that lowers a call is outside, categorically, and there
/// the host compiler reports the missing argument. SIX of them are pinned —
/// a declaration check, a <c>verify</c> row's expectation, an <c>example</c>
/// value, a refined alias's check, a projection handler and a transition
/// arrow's check: <c>ContextualCapabilityThreadingTests</c> measures each in
/// both directions and each keeps a probe. They are outside for two different
/// reasons, and the difference matters to whoever closes them: five hold no
/// <c>using [...]</c> clause at all, so refusing there is a language decision;
/// a transition arrow DOES hold one and <c>TransitionEmitter</c> never reads
/// it, which is a mechanism gap in that emitter.
/// <c>docs/language-reference.md</c> §4.4 names three further places, each
/// measured once by hand and pinned nowhere.
/// </para>
/// <para>
/// A <c>proof</c> or <c>conjecture</c> row is outside for a third reason and
/// stays outside even if the scopes above are taken in: no emitter lowers one.
/// </para>
/// <para>
/// Two questions this rule does not answer itself, and must not.
/// <see cref="ModuleAnalysis.CallCallee"/> says what a target names, from the
/// map the emitter threads capabilities out of
/// (<c>UfcsRewriter.VisibleCalleeCapabilities</c>) — so this rule refuses
/// exactly the spellings the emitter binds, never a subset of them, which is
/// what ADR-0030 asks of a rule that reads a shared spelling.
/// <see cref="AstWalk.EvaluatedChildren"/> says which positions are evaluated,
/// so a pattern head — syntactically a <see cref="Ast.CallExpr"/> — is a binder
/// here as everywhere.
/// </para>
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
                    Check(function, held, call, analysis, diagnostics);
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
        FunctionDecl caller,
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

        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.CallerLacksCalleeCapability,
            $"Function '{caller.Name}' calls contextual function '{callee.Name}', which requires "
            + $"{(missing.Count == 1 ? "capability " : "capabilities ")}{Quoted(missing)}. "
            + HolderClause(caller),
            DiagnosticSeverity.Error,
            call.Location)
        {
            Help = Remedy(caller, missing),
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
