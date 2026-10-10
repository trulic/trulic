using System;
using System.Collections.Generic;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Effect lowering at the CALL SITE (#694). <see cref="FunctionEmitter"/> wraps
/// an emitting function's return in <c>DomainOutcome&lt;T&gt;</c> and a
/// rejecting one's in <c>Result&lt;T, E&gt;</c>; a consumer of the call must
/// read through the same wrapping. Before a statement is emitted, every
/// effectful call in its straight-line expression positions is hoisted, in
/// evaluation order, into a temp that is unwrapped once:
/// <code>
/// var @__trulic_r0 = Send(n);
/// __intents.AddRange(@__trulic_r0.Intents);          // emitting callee
/// var @__trulic_r1 = Risky(n);
/// if (@__trulic_r1.IsError) return Result.Error…;    // rejecting callee
/// </code>
/// and the statement reads <c>@__trulic_r0.Result</c> and
/// <c>@__trulic_r1.Value</c> where the calls stood.
/// <para>
/// A position evaluated only on some paths — an if-expression branch, a
/// match-expression arm, the right operand of <c>&amp;&amp;</c> / <c>||</c>, a
/// lambda body, a decision-table row — is NOT hoisted: a hoist ahead of the
/// test would run the call when the program says it must not. Analysis
/// refuses a call there (<see cref="Diagnostics.DiagnosticCodes.EffectfulCallInConditionalPosition"/>);
/// the statement forms of <c>if</c> and <c>match</c> hoist inside their own
/// block instead. <see cref="AstWalk.ConditionalEdges"/> is the one list of
/// those positions, read by the analyzer and by the hoist.
/// </para>
/// </summary>
public static partial class ExpressionEmitter
{
    /// <summary>The C# text each hoisted call reads as, by node identity.</summary>
    [System.ThreadStatic]
    private static Dictionary<AstNode, string>? _hoisted;

    /// <summary>
    /// Whether the body under emission declares an <c>__intents</c> bag — true
    /// of a function the inferred-emits map names. Without one there is no bag
    /// to merge a callee's intents into, so an emitting call is left verbatim
    /// (<c>probes/694-a-projection-handler-calls-an-emitting-function</c>).
    /// </summary>
    [System.ThreadStatic]
    private static bool _intentsBagInScope;

    /// <summary>
    /// The emitting module's own inferred-emits map, keyed by bare function
    /// name — the map <see cref="FunctionEmitter"/> shapes the declarations
    /// from, so a call to a sibling reads the shape the sibling was given.
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, string>? _ownEmits;

    /// <summary>
    /// The callees in view that directly or transitively emit, built beside
    /// the callee registry (<see cref="BuildCalleeParams(IEnumerable{ValueTuple{AstNode, ModuleDecl}}, ModuleDecl, IReadOnlyList{ModuleDecl}, IReadOnlyDictionary{string, ModuleDecl})"/>)
    /// from each owner's inferred-emits map, so an imported callee reads the
    /// shape its own module emitted it with.
    /// </summary>
    [System.ThreadStatic]
    private static HashSet<string>? _visibleEmits;

    internal static void SetIntentsBagInScope(bool inScope) => _intentsBagInScope = inScope;

    internal static void SetOwnEmits(IReadOnlyDictionary<string, string>? emits) => _ownEmits = emits;

    private static string? HoistedTextOf(AstNode node) =>
        _hoisted is { } hoisted && hoisted.TryGetValue(node, out var text) ? text : null;

    /// <summary>
    /// Whether <paramref name="value"/> is a call to a function that directly
    /// or transitively emits, resolved exactly as the rejection propagation
    /// resolves its callee (<see cref="RejectingCalleeName"/>).
    /// </summary>
    private static bool IsEmittingCall(AstNode value)
    {
        if (value is not CallExpr call)
            return false;
        var name = RejectingCalleeName(call);
        if (name is null)
            return false;
        return _visibleEmits?.Contains(name) == true
               || _ownEmits?.ContainsKey(name) == true;
    }

    /// <summary>
    /// Emits the hoist prelude for every effectful call under
    /// <paramref name="root"/> in a straight-line position, in evaluation
    /// order (a call's arguments before the call), and registers the text each
    /// hoisted call reads as. <paramref name="exempt"/> is the statement's own
    /// top-level value when the statement rule already propagates it.
    /// Returns the nodes registered, for <see cref="ReleaseHoisted"/>.
    /// </summary>
    private static List<AstNode> EmitHoistPrelude(
        StringBuilder sb, AstNode root, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions,
        ref int tempCounter, AstNode? exempt)
    {
        var registered = new List<AstNode>();
        Hoist(sb, root, indent, resultReturnType, resultErrorType, rejectingFunctions,
            ref tempCounter, exempt, registered, matchSubjectPosition: false);
        return registered;
    }

    private static void Hoist(
        StringBuilder sb, AstNode node, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions,
        ref int tempCounter, AstNode? exempt, List<AstNode> registered, bool matchSubjectPosition)
    {
        foreach (var (child, conditional) in AstWalk.ConditionalEdges(node))
        {
            if (!conditional)
            {
                Hoist(sb, child, indent, resultReturnType, resultErrorType, rejectingFunctions,
                    ref tempCounter, exempt, registered, matchSubjectPosition: node is MatchExpr { Handling: not null });
            }
        }

        if (node is not CallExpr call || ReferenceEquals(node, exempt))
            return;
        // A call that is the subject of a handling-form `match` (language
        // reference §4.2) is read by its arms as the Result, so it is not
        // propagated. A match the rewriter did not read as the handling form,
        // such as one over a callee that both rejects and emits, handles no
        // rejection: its subject propagates and unwraps like any other call,
        // as the rejection call graph (RejectionSites.Unhandled) counts it.
        if (matchSubjectPosition && RejectsOnAnyChannel(call, rejectingFunctions))
            return;
        var rejects = IsSameTypeRejectingCall(call, resultErrorType, rejectingFunctions)
            && ResolvesInTheVisibleRegistry(call);
        var emits = IsEmittingCall(call) && _intentsBagInScope;
        if (!rejects && !emits)
            return;

        var temp = $"@__trulic_r{tempCounter++}";
        string text;
        try
        {
            text = Emit(call);
        }
        catch
        {
            ReleaseHoisted(registered);
            throw;
        }
        sb.AppendLine($"{indent}var {temp} = {text};");
        var value = temp;
        if (rejects)
        {
            sb.AppendLine($"{indent}if ({temp}.IsError) return {EmittedTypeNames.Result}.Error<{resultReturnType}, {resultErrorType}>({temp}.Error);");
            value += ".Value";
        }
        if (emits)
        {
            sb.AppendLine($"{indent}__intents.AddRange({value}.Intents);");
            value += ".Result";
        }
        _hoisted ??= new Dictionary<AstNode, string>(
            RejectionSites.ReferenceComparer<AstNode>.Instance);
        _hoisted[call] = value;
        registered.Add(call);
    }

    /// <summary>
    /// Whether the callee of <paramref name="call"/> declares a <c>rejects</c>
    /// channel at all — the caller's or another. Read from the visible
    /// registry, else from the project-wide propagation map.
    /// </summary>
    private static bool RejectsOnAnyChannel(CallExpr call,
        IReadOnlyDictionary<string, string>? rejectingFunctions)
    {
        if (call.Target is MemberAccessExpr && TemporalRejectsOf(call) is not null)
            return true;
        var name = RejectingCalleeName(call);
        if (name is null)
            return false;
        if (_visibleRejects is not null)
            return _visibleRejects.ContainsKey(name);
        return rejectingFunctions?.ContainsKey(name) == true;
    }

    /// <summary>
    /// Whether the hoist may take a BARE-named callee as rejecting. The
    /// statement rule keeps the project-wide map for a bare name (#704); the
    /// hoist reaches positions that never propagated before, so it takes a
    /// bare name only when the visible registry — the module's own functions
    /// and its imports — declares that callee as rejecting. With no registry
    /// (an emitter test calling <see cref="EmitBlock"/> directly) the map
    /// stands, as it does for the statement rule.
    /// </summary>
    private static bool ResolvesInTheVisibleRegistry(CallExpr call)
    {
        if (call.Target is not IdentifierExpr id || _visibleRejects is null)
            return true;
        return _visibleRejects.ContainsKey(id.Name);
    }

    /// <summary>Forgets the registrations a statement's prelude made, so a
    /// later emission of the same node — a second emit of the module — lowers
    /// the call afresh rather than reading a temp that no longer exists.</summary>
    private static void ReleaseHoisted(List<AstNode> registered)
    {
        if (_hoisted is null)
            return;
        foreach (var node in registered)
            _hoisted.Remove(node);
    }

    /// <summary>
    /// Whether the statement rule propagates <paramref name="value"/> on its
    /// own: a same-channel rejecting call that does not also emit. An emitting
    /// call always goes through the hoist, because its value must be read
    /// through <c>.Result</c> and its intents merged.
    /// </summary>
    private static bool StatementRulePropagates(AstNode value,
        string? resultErrorType, IReadOnlyDictionary<string, string>? rejectingFunctions) =>
        value is CallExpr call
        && IsSameTypeRejectingCall(call, resultErrorType, rejectingFunctions)
        && !(IsEmittingCall(call) && _intentsBagInScope);
}
