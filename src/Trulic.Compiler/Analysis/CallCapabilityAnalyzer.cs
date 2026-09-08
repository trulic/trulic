using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Refuses a call whose <c>contextual</c> callee declares a capability the
/// CALLING FUNCTION does not hold (TRULIC2119, #655's last paragraph and #657).
/// <c>docs/language-reference.md</c> §4.4 states the rule and where it stops;
/// this is the code that holds it.
/// <para>
/// SCOPE. The rule reaches a call in a FUNCTION — its body and its
/// <c>check</c> clauses, which <c>FunctionEmitter</c> lowers into one emitted
/// method under one capability scope, because that emitter is the only site
/// that calls <c>ExpressionEmitter.SetCapabilityContext</c>. Six other scopes
/// lower a call and are outside for two different reasons, and the difference
/// matters to whoever closes them: five hold no <c>using [...]</c> clause at
/// all, so refusing there is a language decision; a transition arrow DOES hold
/// one and <c>TransitionEmitter</c> never reads it, which is a mechanism gap
/// in that emitter. <c>ContextualCapabilityThreadingTests</c> measures all six
/// in both directions, and each keeps a probe.
/// </para>
/// <para>
/// A <c>proof</c> or <c>conjecture</c> row is outside for a third reason and
/// stays outside even if the scopes above are taken in: no emitter lowers one.
/// </para>
/// <para>
/// Three questions this rule does not answer itself.
/// <see cref="ModuleAnalysis.CallCallee"/> says what a target names, under the
/// import discipline the emitters read (ADR-0030).
/// <see cref="AstWalk.EvaluatedChildren"/> says which positions are evaluated,
/// so a pattern head — syntactically a <see cref="Ast.CallExpr"/> — is a binder
/// here as everywhere. <see cref="BoundSites"/> types the receiver of a member
/// spelling, so an inner binding that shadows an outer one answers.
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
            {
                var types = TypesAtEachCall(function, root, analysis);
                foreach (var call in Calls(root))
                    Check(function, held, call, types, analysis, diagnostics);
            }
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

    /// <summary>
    /// The value scope at every call the binder reaches, keyed by node
    /// IDENTITY. <see cref="BoundSites"/> owns let-shadowing, lambda parameters
    /// and match-arm payload bindings, so a receiver spelled like an enclosing
    /// parameter is typed by the binding that is actually in scope there.
    /// <para>
    /// The binder selects the TYPES; it does not select which calls are
    /// checked. That stays <see cref="Descendants"/>'s evaluated walk, because
    /// the binder must visit pattern positions to bind them and a pattern head
    /// is not a call.
    /// </para>
    /// </summary>
    private static Dictionary<AstNode, BoundSite> TypesAtEachCall(
        FunctionDecl function, AstNode root, ModuleAnalysis analysis)
    {
        var scope = new Dictionary<string, string>(System.StringComparer.Ordinal);
        var types = new Dictionary<string, TypeRef>(System.StringComparer.Ordinal);
        foreach (var p in function.Params)
        {
            scope[p.Name] = p.Type.Name;
            types[p.Name] = p.Type;
        }

        var codeRoot = new CodeRoot(
            root, scope, function.Name, function.Name,
            SyntacticExhaustiveness: true, InitialGuards: [],
            CodeRootKind.FunctionBody, types);

        var byNode = new Dictionary<AstNode, BoundSite>(NodeIdentity.Instance);
        foreach (var site in BoundSites.Collect(codeRoot, analysis, n => n is CallExpr))
            byNode[site.Node] = site;
        return byNode;
    }

    /// <summary>An AST node is a record, so value equality would fold two calls
    /// that read the same but stand in different scopes. The key is the node
    /// itself.</summary>
    private sealed class NodeIdentity : IEqualityComparer<AstNode>
    {
        public static NodeIdentity Instance { get; } = new();

        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);

        public int GetHashCode(AstNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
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
        IReadOnlyDictionary<AstNode, BoundSite> typesAtCall,
        ModuleAnalysis analysis,
        List<Diagnostic> diagnostics)
    {
        // One resolution answers both halves, so the name this message carries
        // is the name the index resolved rather than a second reading of the
        // same node.
        var receiverType = ReceiverType(call, typesAtCall);
        if (analysis.CallCallee(call.Target, receiverType) is not { Capabilities.Count: > 0 } callee)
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
    /// The declared type of a member call's receiver, from the binder's scope at
    /// that call. Null for any other target shape, and for a receiver the binder
    /// does not type — a call result, an unwrapped <c>Option</c>, a field hop.
    /// <para>
    /// Null is a DECLINE at the member arm, which is what
    /// <c>UfcsRewriter.TryRewriteUfcsCall</c> does with the same receiver, so
    /// the rule says nothing about a spelling the emitted code has not resolved
    /// either. <c>probes/979-a-member-call-a-receiver-the-binder-cannot-type</c>
    /// records which side of the invariant that lands on, as ADR-0030 asks.
    /// </para>
    /// </summary>
    private static TypeRef? ReceiverType(
        CallExpr call, IReadOnlyDictionary<AstNode, BoundSite> typesAtCall)
    {
        if (call.Target is not MemberAccessExpr { Object: IdentifierExpr receiver })
            return null;
        if (!typesAtCall.TryGetValue(call, out var site))
            return null;
        if (site.Types.TryGetValue(receiver.Name, out var declared))
            return declared;
        // An unannotated `let` keeps its inferred type NAME and no `TypeRef`,
        // by the binder's own rule. A bare name cannot carry type arguments, so
        // a generic slot declines against it rather than matching on the head.
        return site.Scope.TryGetValue(receiver.Name, out var name)
            ? TypeRef.Simple(name)
            : null;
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
