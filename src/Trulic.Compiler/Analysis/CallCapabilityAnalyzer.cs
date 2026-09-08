using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a call whose <c>contextual</c> callee declares a capability the
/// CALLING FUNCTION does not hold (TRULIC2119, #655's last paragraph and #657).
/// <para>
/// <c>FunctionEmitter</c> appends one required parameter per declared
/// capability (ADR-0011), so a call site fills those parameters from the
/// capabilities the caller itself declares — its <c>using [...]</c> list, which
/// a <c>pure</c> function does not have. Where the caller cannot supply one,
/// <c>ExpressionEmitter.CapabilityArgumentsFor</c> declines to thread it,
/// because threading a name nothing binds turns a missing argument into an
/// unresolved identifier. The program then reached Roslyn as CS7036 with
/// <c>compile check</c> clean, which is the invariant this rule holds.
/// </para>
/// <para>
/// ONE relation, so one code: does the caller's capability set cover the
/// callee's? A <c>pure</c> caller answers with the empty set and a
/// <c>contextual</c> caller with its declared list, and the two quantifiers the
/// issues name are the same question asked of those two sets.
/// </para>
/// <para>
/// SCOPE, and this is the surface that states it. The rule reaches a call in a
/// FUNCTION — its body and its <c>check</c> clauses, which
/// <c>FunctionEmitter</c> lowers into one emitted method under one capability
/// scope, because that emitter is the only site that calls
/// <c>ExpressionEmitter.SetCapabilityContext</c>. Six other scopes lower a call
/// and are outside, each with its own probe, and they are outside for TWO
/// different reasons:
/// <list type="bullet">
///   <item>A <c>verify</c> row's expectation, an <c>example</c> value, a shape
///   declaration check, a refined alias check and a projection handler hold no
///   <c>using [...]</c> clause at all. Refusing there would refuse a program
///   whose author has no clause to extend, which is a language decision this
///   rule does not take.</item>
///   <item>A transition arrow is NOT that case, and saying it is would be
///   false: a <c>transitions</c> block does declare <c>using [...]</c>, and
///   <c>TransitionEmitter</c> puts those capability parameters on the emitted
///   entry method. It never establishes the capability context, so that scope
///   gets neither the threading nor this rule. That is a mechanism gap in the
///   emitter — #655's titled half one scope over — not a language question,
///   and closing it belongs to the emitter rather than here.</item>
/// </list>
/// Every one of the six still emits CS7036, measured in both directions by
/// <c>ContextualCapabilityThreadingTests</c> and by a probe per scope.
/// </para>
/// <para>
/// A <c>proof</c> or <c>conjecture</c> row is outside for a third reason and
/// stays outside even if the scopes above are taken in: no emitter lowers one.
/// A proof is encoded for the SMT solver and a conjecture is evaluated by
/// <c>ConjectureSampler</c>'s interpreter, so a contextual call there emits and
/// runs today.
/// </para>
/// <para>
/// A PATTERN head is not a call site. <c>Ready(v) =&gt;</c> parses as a
/// <see cref="Ast.CallExpr"/> identical to a call, so this rule descends
/// <see cref="AstWalk.EvaluatedChildren"/>: it is an EDGE consumer, and the
/// pattern edges are what that walk excludes.
/// </para>
/// <para>
/// What a call target NAMES is <see cref="ModuleAnalysis.CallCallee"/>'s
/// answer, not a name test of this rule's own: that index admits a spelling
/// only where the import discipline the emitters read admits it (ADR-0030), so
/// a variant construction sharing a function's name declines there rather than
/// being filtered out here.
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

            foreach (var root in LoweredRoots(function))
                foreach (var call in Calls(root))
                    Check(function, held, call, analysis, diagnostics);
        }

        return diagnostics;
    }

    /// <summary>
    /// The expressions <c>FunctionEmitter</c> lowers into the emitted method,
    /// which is the extent of one capability scope: the body, and each
    /// <c>check</c> clause's condition and rejection payload. The verify /
    /// proof / conjecture rows a function also carries are NOT here.
    /// </summary>
    private static IEnumerable<AstNode> LoweredRoots(FunctionDecl function)
    {
        if (function.Body is not null)
            yield return function.Body;
        foreach (var check in function.Checks)
        {
            yield return check.Condition;
            yield return check.RejectsExpr;
        }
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
        if (NamesATransitionEntry(caller, call.Target, analysis))
            return;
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

    /// <summary>
    /// Whether a member spelling names a <c>transitions</c> entry its own
    /// receiver declares, which is a different construct from a function that
    /// shares the word.
    /// <para>
    /// The question is asked of the RECEIVER, so it is asked only where the
    /// receiver's declared type is known — a parameter of the calling function.
    /// A receiver this rule cannot type is NOT declined: the rule holds the
    /// check-versus-emit invariant, and a decline is the side that ships
    /// CS7036, so an unknown receiver is judged on the call instead. A name
    /// alone cannot answer it either, which is why the index is keyed by the
    /// pair.
    /// </para>
    /// <para>
    /// Both sides of the decline are recorded, as ADR-0030 asks:
    /// <c>probes/979-a-member-call-a-transition-entry-owns</c> is the call this
    /// declines, and
    /// <c>probes/979-a-member-call-an-unrelated-entry-shadows</c> is the call it
    /// must not.
    /// </para>
    /// </summary>
    private static bool NamesATransitionEntry(
        FunctionDecl caller, AstNode target, ModuleAnalysis analysis)
    {
        if (target is not MemberAccessExpr { Object: IdentifierExpr receiver } member)
            return false;

        var declaredType = caller.Params
            .FirstOrDefault(p => string.Equals(p.Name, receiver.Name, System.StringComparison.Ordinal))
            ?.Type.Name;

        return analysis.DeclaresTransitionEntry(declaredType, member.MemberName);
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
    private static string HolderClause(FunctionDecl caller) =>
        caller.Kind != FunctionKind.Contextual
            ? "A pure function holds no capability."
            : caller.Capabilities.Count == 0
                ? $"'{caller.Name}' is contextual and declares no capability."
                : $"'{caller.Name}' declares `using [{string.Join(", ", caller.Capabilities)}]`.";

    private static string Remedy(FunctionDecl caller, IReadOnlyList<string> missing) =>
        caller.Kind == FunctionKind.Contextual
            ? $"Add {Quoted(missing)} to the `using [...]` clause of '{caller.Name}', or call a "
              + "function that requires no capability."
            : $"Declare '{caller.Name}' as `contextual` with `using [{string.Join(", ", missing)}]`, "
              + "or call a function that requires no capability.";
}
