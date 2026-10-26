using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The refusal half of the call-site effect lowering (#694). The emitter
/// hoists a rejecting or emitting call ahead of its statement
/// (<c>ExpressionEmitter.EmitHoistPrelude</c>), which it can only do for a
/// position the statement evaluates unconditionally. A call under a
/// conditional edge of an EXPRESSION — <see cref="AstWalk.ConditionalEdges"/>
/// names them — is refused here as
/// <see cref="DiagnosticCodes.EffectfulCallInConditionalPosition"/>, so it
/// neither reaches the host compiler as a spliced wrapper (#707) nor compiles
/// with its intents dropped (#669).
/// <para>
/// Only a call the lowering would otherwise propagate is refused: a rejecting
/// callee whose channel the caller carries, or an emitting callee. A rejecting
/// call the caller cannot carry is already <see cref="DiagnosticCodes.UnhandledRejection"/>,
/// <see cref="DiagnosticCodes.IncompatibleRejection"/> or
/// <see cref="DiagnosticCodes.ProjectionRejectionWithoutContract"/>, and a
/// rejecting call that is the subject of a <c>match</c> is the handling form,
/// which is not propagated wherever it sits.
/// </para>
/// </summary>
public sealed partial class TypeChecker
{
    private void CheckEffectfulCallsInConditionalPositions(ModuleDecl module)
    {
        var functionsByName = RejectionSites.IndexModuleFunctions(module);

        foreach (var func in module.Declarations.OfType<FunctionDecl>())
        {
            var host = $"Function '{func.Name}'";
            RefuseEffectfulCallsInChecks(func.Checks, func.Rejects, host, module, functionsByName);
            if (func.Body is null) continue;
            WalkStatementContext(func.Body, func.Rejects, host, module, functionsByName);
        }

        // A declaration's `check` carries no rejection channel: any rejecting
        // or emitting callee is refused there.
        foreach (var alias in module.Declarations.OfType<TypeAliasDecl>())
            RefuseEffectfulCallsInChecks(alias.Checks, null, $"Alias '{alias.Name}'", module, functionsByName);
        foreach (var shape in module.Declarations.OfType<ShapeDecl>())
        {
            RefuseEffectfulCallsInChecks(shape.Checks, null, $"Shape '{shape.Name}'", module, functionsByName);
            RefuseEffectfulCallsInTransitionChecks(shape.Transitions, $"shape '{shape.Name}'", module, functionsByName);
        }
        foreach (var entity in module.Declarations.OfType<EntityDecl>())
        {
            RefuseEffectfulCallsInChecks(entity.Checks, null, $"Entity '{entity.Name}'", module, functionsByName);
            RefuseEffectfulCallsInTransitionChecks(entity.Transitions, $"entity '{entity.Name}'", module, functionsByName);
        }
        foreach (var union in module.Declarations.OfType<UnionDecl>())
            RefuseEffectfulCallsInTransitionChecks(union.Transitions, $"union '{union.Name}'", module, functionsByName);

        foreach (var projection in module.Declarations.OfType<ProjectionDecl>())
        {
            foreach (var handler in projection.Handlers)
            {
                var host = $"Projection '{projection.Name}' handler for '{handler.EventVariantName}'";
                _inHandler = true;
                try
                {
                    WalkStatementContext(handler.Body, projection.Rejects, host, module, functionsByName);
                }
                finally
                {
                    _inHandler = false;
                }
                RefuseEmittingCallsInHandler(handler.Body, host, functionsByName);
            }
        }
    }

    /// <summary>Whether the walk is inside a projection handler, where an
    /// emitting call is TRULIC2140 in every position and the conditional
    /// rule reports only rejections.</summary>
    private bool _inHandler;

    /// <summary>
    /// A projection handler carries no intents bag: the emitter leaves an
    /// emitting call verbatim there, which is the host compiler's error to
    /// report. So the call is refused here instead
    /// (<see cref="DiagnosticCodes.EmittingCallInProjectionHandler"/>), in
    /// every position, until a projection can carry a callee's intents.
    /// </summary>
    private void RefuseEmittingCallsInHandler(
        AstNode node, string host, Dictionary<string, FunctionDecl> functionsByName)
    {
        if (node is CallExpr call && CalleeSpelling(call) is { } site
            && ResolveCallee(site.Qualifier, site.Name, functionsByName, out _) is not null
            && _activeAnalysis!.CallEmits(call.Target))
        {
            var written = site.Qualifier is null ? site.Name : site.Qualifier + "." + site.Name;
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.EmittingCallInProjectionHandler,
                $"{host} calls '{written}', which emits; a projection handler cannot carry a callee's "
                + "intents, so call a function that does not emit",
                DiagnosticSeverity.Error,
                call.Location));
        }
        // Evaluated children only: a match-arm or table-row pattern `Ready(v)`
        // parses as a CallExpr and names no function.
        foreach (var child in AstWalk.EvaluatedChildren(node))
            RefuseEmittingCallsInHandler(child, host, functionsByName);
    }

    private void RefuseEffectfulCallsInTransitionChecks(
        TransitionsBlock? transitions, string owner, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName)
    {
        if (transitions is null) return;
        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
            {
                // A `when` guard (#744) is lowered as a switch-arm predicate,
                // with no statement to hoist a call ahead of, like a check.
                if (arrow.Guard is { } guard)
                    RefuseEffectfulCallsInCheck(guard, null, anyRejection: true,
                        $"Transition '{entry.Name}' of {owner}", module, functionsByName, matchSubject: false,
                        clause: "a `when` guard");
                RefuseEffectfulCallsInChecks(arrow.Checks, null, $"Transition '{entry.Name}' of {owner}", module, functionsByName);
            }
        }
    }

    private void RefuseEffectfulCallsInChecks(
        IReadOnlyList<CheckClause> checks, TypeRef? callerRejects, string host, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName)
    {
        foreach (var check in checks)
        {
            RefuseEffectfulCallsInCheck(check.Condition, callerRejects, anyRejection: callerRejects is null,
                host, module, functionsByName, matchSubject: false);
        }
    }

    /// <summary>
    /// A <c>check</c> clause is lowered as a plain predicate (ahead of a
    /// function's body in <c>FunctionEmitter</c>, in a declaration's validator
    /// otherwise), with no statement of its own to hoist a call ahead of, and
    /// the solver reads it as a predicate too. So a call the lowering would
    /// propagate is refused in every position of the condition
    /// (<see cref="DiagnosticCodes.EffectfulCallInCheckClause"/>). A
    /// declaration's <c>check</c> carries no rejection channel at all, so
    /// <paramref name="anyRejection"/> refuses a callee rejecting on any
    /// channel there.
    /// </summary>
    private void RefuseEffectfulCallsInCheck(
        AstNode node, TypeRef? callerRejects, bool anyRejection, string host, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName, bool matchSubject,
        string clause = "a `check` clause")
    {
        if (node is CallExpr call
            && EffectOf(call, callerRejects, module, functionsByName, matchSubject, anyRejection) is { } effect)
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.EffectfulCallInCheckClause,
                $"{host} calls {effect} in {clause}, which is a precondition and cannot "
                + "carry the call's effect; bind the call in the body and test its value there",
                DiagnosticSeverity.Error,
                call.Location));
        }
        foreach (var child in AstWalk.EvaluatedChildren(node))
        {
            RefuseEffectfulCallsInCheck(child, callerRejects, anyRejection, host, module, functionsByName,
                matchSubject: node is MatchExpr { Handling: not null } match && ReferenceEquals(child, match.Subject),
                clause);
        }
    }

    private static (string? Qualifier, string Name)? CalleeSpelling(CallExpr call) => call.Target switch
    {
        IdentifierExpr id => (null, id.Name),
        QualifiedIdentifierExpr { Parts.Count: >= 2 } qid
            => (string.Join(".", qid.Parts.Take(qid.Parts.Count - 1)), qid.Parts[qid.Parts.Count - 1]),
        _ => null,
    };

    /// <summary>
    /// A block is a statement context: each statement hoists its own calls, so
    /// the walk restarts unconditional at every statement, including the
    /// blocks of an <c>if</c> statement and the arms of a statement-shaped
    /// <c>match</c> (its guards stay conditional: they sit in the case label).
    /// </summary>
    private void WalkStatementContext(
        Block block, TypeRef? callerRejects, string host, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName)
    {
        foreach (var statement in block.Statements)
            WalkStatement(statement, callerRejects, host, module, functionsByName);
        if (block.TrailingExpr is not null)
            WalkStatement(block.TrailingExpr, callerRejects, host, module, functionsByName);
    }

    private void WalkStatement(
        AstNode statement, TypeRef? callerRejects, string host, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName)
    {
        switch (statement)
        {
            case IfStatement ifs:
                Walk(ifs.Condition, null, callerRejects, host, module, functionsByName);
                WalkStatementContext(ifs.ThenBlock, callerRejects, host, module, functionsByName);
                if (ifs.ElseBlock is not null)
                    WalkStatementContext(ifs.ElseBlock, callerRejects, host, module, functionsByName);
                return;
            case MatchExpr match when BlockReturnSemantics.IsStatementShaped(match):
                WalkStatementMatch(match, callerRejects, host, module, functionsByName);
                return;
            case ExprStatement { Expression: MatchExpr match } when BlockReturnSemantics.IsStatementShaped(match):
                WalkStatementMatch(match, callerRejects, host, module, functionsByName);
                return;
            default:
                Walk(statement, null, callerRejects, host, module, functionsByName);
                return;
        }
    }

    private void WalkStatementMatch(
        MatchExpr match, TypeRef? callerRejects, string host, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName)
    {
        Walk(match.Subject, null, callerRejects, host, module, functionsByName,
            matchSubject: match.Handling is not null);
        foreach (var arm in match.Arms)
        {
            if (arm.Guard is not null)
                Walk(arm.Guard, "a match guard", callerRejects, host, module, functionsByName);
            if (arm.Body is Block armBlock)
                WalkStatementContext(armBlock, callerRejects, host, module, functionsByName);
            else
                WalkStatement(arm.Body, callerRejects, host, module, functionsByName);
        }
    }

    /// <param name="position">The conditional position the walk is under, or
    /// null while every edge so far was unconditional.</param>
    private void Walk(
        AstNode node, string? position, TypeRef? callerRejects, string host, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName, bool matchSubject = false)
    {
        if (node is CallExpr call && position is not null)
        {
            var effect = EffectOf(call, callerRejects, module, functionsByName, matchSubject);
            if (effect is not null)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.EffectfulCallInConditionalPosition,
                    $"{host} calls {effect} in {position}, which runs only on some paths; "
                    + "write the `if` or `match` as a statement, or bind the call with `let` before "
                    + "the expression, which runs it on every path",
                    DiagnosticSeverity.Error,
                    call.Location));
            }
        }

        foreach (var (child, conditional) in AstWalk.ConditionalEdges(node))
        {
            var childPosition = conditional ? PositionName(node, child) : position;
            Walk(child, childPosition, callerRejects, host, module, functionsByName,
                matchSubject: node is MatchExpr { Handling: not null } match && ReferenceEquals(child, match.Subject));
        }
    }

    private static string PositionName(AstNode parent, AstNode child) => parent switch
    {
        IfExpr => "an `if` expression branch",
        MatchExpr match when match.Arms.Any(arm => ReferenceEquals(arm.Guard, child)) => "a match guard",
        MatchExpr => "a `match` expression arm",
        BinaryExpr chain => $"the right operand of `{chain.Operator}`",
        LambdaExpr => "a lambda body",
        TableExpr => "a decision-table row",
        _ => "a conditional position",
    };

    /// <summary>
    /// How the lowering would describe the call it propagates, or null when it
    /// would not propagate this call at all. With <paramref name="anyRejection"/>
    /// a callee rejecting on any channel counts, for a host that carries none.
    /// </summary>
    private string? EffectOf(
        CallExpr call, TypeRef? callerRejects, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName, bool matchSubject, bool anyRejection = false)
    {
        // A civil conversion the caller's channel carries (#797).
        if (_conversions is not null && _conversions.TryGetValue(call, out var member))
        {
            return !matchSubject
                   && callerRejects is not null
                   && string.Equals(callerRejects.Name, member.Rejects, StringComparison.Ordinal)
                ? $"{TemporalRejection.Describe(member)} (which rejects '{member.Rejects}')"
                : null;
        }

        if (CalleeSpelling(call) is not { } site)
            return null;
        var callee = ResolveCallee(site.Qualifier, site.Name, functionsByName, out var declaringModule);
        if (callee is null)
            return null;
        var written = site.Qualifier is null ? site.Name : site.Qualifier + "." + site.Name;

        var calleeRejects = ExternContracts.GetEffectiveRejects(callee);
        var propagatesRejection = calleeRejects is not null
            && !matchSubject
            && (anyRejection
                || (callerRejects is not null
                    && IncompatibleChannel(callerRejects, calleeRejects, declaringModule) is null));
        // A callee that also emits has no handling form, so its call is never
        // a handled subject (`matchSubject` is false for it) and is hoisted.
        var emits = !_inHandler && _activeAnalysis!.CallEmits(call.Target);

        return (propagatesRejection, emits) switch
        {
            (true, true) => $"'{written}' (which rejects '{calleeRejects!.Name}' and emits)",
            (true, false) => $"'{written}' (which rejects '{calleeRejects!.Name}')",
            (false, true) => $"'{written}' (which emits)",
            _ => null,
        };
    }
}
