using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public sealed partial class TypeChecker
{
    private void CheckEffectfulCallsInConditionalPositions(BoundModule hir)
    {
        var functionsByName = RejectionSites.IndexModuleFunctions(hir.Syntax);

        foreach (var func in hir.DeclarationsOf<BoundFunctionDecl>())
        {
            var host = $"Function '{func.Name}'";
            RefuseEffectfulCallsInChecks(func.Checks, func, host, hir, functionsByName);
            // A check without a `rejects` clause is refused at its head (ContractValidator).
            if (func.EffectiveRejects is not null)
                foreach (var check in func.Checks)
                    Walk(check.Rejects, null, func, host, hir, functionsByName);
            if (func.Body is null) continue;
            WalkStatementContext(func.Body, func, host, hir, functionsByName);
        }

        foreach (var alias in hir.DeclarationsOf<BoundTypeAliasDecl>())
        {
            RefuseEffectfulCallsInChecks(alias.Checks, null, $"Alias '{alias.Name}'", hir, functionsByName);
            RefuseEffectfulCallsInRejections(alias.Checks, $"Alias '{alias.Name}'", hir, functionsByName);
        }
        foreach (var shape in hir.DeclarationsOf<BoundShapeDecl>())
        {
            RefuseEffectfulCallsInChecks(shape.Checks, null, $"Shape '{shape.Name}'", hir, functionsByName);
            RefuseEffectfulCallsInRejections(shape.Checks, $"Shape '{shape.Name}'", hir, functionsByName);
            RefuseEffectfulCallsInTransitionChecks(ActiveTransitionsOf(shape, hir), $"shape '{shape.Name}'", hir, functionsByName);
        }
        foreach (var entity in hir.DeclarationsOf<BoundEntityDecl>())
        {
            RefuseEffectfulCallsInChecks(entity.Checks, null, $"Entity '{entity.Name}'", hir, functionsByName);
            RefuseEffectfulCallsInRejections(entity.Checks, $"Entity '{entity.Name}'", hir, functionsByName);
            RefuseEffectfulCallsInTransitionChecks(ActiveTransitionsOf(entity, hir), $"entity '{entity.Name}'", hir, functionsByName);
        }
        foreach (var union in hir.DeclarationsOf<BoundUnionDecl>())
            RefuseEffectfulCallsInTransitionChecks(union.Transitions, $"union '{union.Name}'", hir, functionsByName);

        foreach (var decl in hir.Declarations)
            RefuseEffectfulCallsInSpecification(decl, hir, functionsByName);
        RefuseEffectsInLambdaBodies(hir);
    }

    /// <summary>A callback runs once per element, or not at all, so a lambda body has no channel for a rejection or
    /// an intent.</summary>
    private void RefuseEffectsInLambdaBodies(BoundModule hir)
    {
        var refused = new HashSet<BoundNode>(RejectionSites.ReferenceComparer<BoundNode>.Instance);
        foreach (var lambda in hir.Declarations.SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundLambda>())
        {
            foreach (var node in HirWalk.DescendantsAndSelf(lambda.Body))
            {
                var (statement, instead) = node switch
                {
                    BoundReject => ("reject", "return a value that the function tests, and reject there"),
                    BoundEmit => ("emit", "return a value and emit from the function"),
                    _ => (null, null),
                };
                if (statement is null || !refused.Add(node)) continue;
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.EffectfulCallInConditionalPosition,
                    $"A lambda body cannot `{statement}`: the callback runs once per element, or not at all, "
                    + $"and has no channel for the effect; {instead}",
                    DiagnosticSeverity.Error,
                    node.Location));
            }
        }
    }

    private void RefuseEffectfulCallsInSpecification(
        BoundDecl decl, BoundModule hir, Dictionary<string, FunctionDeclarationSyntax> functionsByName)
    {
        var name = decl switch
        {
            BoundFunctionDecl function => function.Name,
            BoundTypeAliasDecl alias => alias.Name,
            BoundRecordDecl record => record.Name,
            BoundUnionDecl union => union.Name,
            _ => null,
        };
        if (name is null) return;
        foreach (var (root, payloadOnly) in EmittedSpecificationRoots(decl, hir))
        {
            var unwrapped = root is BoundExpr expr ? HirBinder.Unwrap(expr) : root;
            foreach (var value in payloadOnly ? HirWalk.EvaluatedChildren(unwrapped) : [unwrapped])
                RefuseEffectfulCallsInValue(value, $"A `verify` row of '{name}'", "a row",
                    decl as BoundFunctionDecl, hir, functionsByName, matchSubject: false, inVerifyRow: true);
        }
        if (decl is BoundRecordDecl recordDecl)
        {
            foreach (var example in recordDecl.Examples)
                foreach (var field in example.Fields)
                    RefuseEffectfulCallsInValue(field.Value, $"An `example` value of '{name}'", "an example value",
                        null, hir, functionsByName, matchSubject: false, inVerifyRow: false);
        }
    }

    private static IEnumerable<(BoundNode Root, bool PayloadOnly)> EmittedSpecificationRoots(BoundDecl decl, BoundModule hir)
    {
        switch (decl)
        {
            case BoundTypeAliasDecl alias:
                foreach (var verify in alias.Verify)
                    foreach (var row in verify.Rows)
                        foreach (var root in EmittedRowRoots(row, transitionRows: false, wholeRecord: false))
                            yield return root;
                break;
            case BoundFunctionDecl fn:
                foreach (var verify in fn.Verify)
                    foreach (var row in verify.Rows)
                        foreach (var root in EmittedRowRoots(row, transitionRows: false, wholeRecord: false))
                            yield return root;
                break;
            case BoundRecordDecl record:
                if (ActiveTransitionsOf(record, hir) is { } recordTransitions)
                    foreach (var verify in recordTransitions.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in EmittedRowRoots(row, transitionRows: true, recordTransitions.WholeRecord))
                                yield return root;
                break;
            case BoundUnionDecl { Transitions: { } unionTransitions }:
                foreach (var verify in unionTransitions.Verify)
                    foreach (var row in verify.Rows)
                        foreach (var root in EmittedRowRoots(row, transitionRows: true, unionTransitions.WholeRecord))
                            yield return root;
                break;
        }
    }

    private static IEnumerable<(BoundNode Root, bool PayloadOnly)> EmittedRowRoots(
        BoundVerifyRow row, bool transitionRows, bool wholeRecord)
    {
        var fromState = wholeRecord ? TransitionFacts.FromStateOf(row) : null;
        var hasHead = transitionRows && row.CalledTransition is not null;
        for (var i = 0; i < row.Inputs.Length; i++)
        {
            var input = row.Inputs[i];
            if (fromState is not null && ReferenceEquals(input.Value, fromState)) continue;
            yield return (input.Value, hasHead && i == 0);
        }
        var expected = row.Expectation;
        if (expected.Equality is { } eq) yield return (eq, false);
        if (expected.Law is { } law) yield return (law, false);
        if (expected.Rejects is { } rej) yield return (rej, true);
        if (expected.Emits is { } emits)
            foreach (var emitted in emits)
                yield return (emitted, false);
        if (expected.PatternItems is { } items)
        {
            foreach (var item in items)
            {
                if (item.Field is { } field) yield return (field, false);
                if (item.Predicate is { } predicate) yield return (predicate, false);
            }
        }
    }

    private static BoundFunctionDecl? AppliedFunction(BoundNode node, BoundFunctionDecl? underTest) =>
        underTest is not null
        && (node is BoundCall { Callee: var callee } && HirBinder.Unwrap(callee) is BoundIt
            || node is BoundIt && underTest.Parameters.Length == 0)
            ? underTest
            : null;

    private void RefuseEffectfulCallsInValue(
        BoundNode node, string host, string position, BoundFunctionDecl? underTest, BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> functionsByName, bool matchSubject, bool inVerifyRow,
        bool unhandledMatchSubject = false)
    {
        var unwrapped = node is BoundExpr expr ? HirBinder.Unwrap(expr) : node;
        var applied = AppliedFunction(unwrapped, underTest);
        if (EffectOf(unwrapped, null, hir, functionsByName, matchSubject, anyRejection: true, applied,
                handlesEmits: inVerifyRow && matchSubject) is { } effect)
        {
            var rejectsRow = CallsTheFunctionUnderTest(unwrapped, applied, underTest, hir, functionsByName)
                             && underTest!.EffectiveRejects is not null
                ? "; to test that it rejects, write a `rejects` row"
                : "";
            var emitLimit = inVerifyRow ? "" : " and does not emit";
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.EffectfulCallInCheckClause,
                $"{host} calls {effect.Description}; {position} has no channel for a rejection or an intent; "
                + $"write the value the call returns, or a `match` over it (§4.2) when it rejects on one owner{emitLimit}"
                + rejectsRow
                + (unhandledMatchSubject && effect.MatchLimit is { } limit ? "; " + limit : ""),
                DiagnosticSeverity.Error,
                unwrapped.Location));
        }
        IEnumerable<BoundNode> children = applied is not null && unwrapped is BoundCall call
            ? call.Arguments
            : HirWalk.EvaluatedChildren(unwrapped);
        foreach (var child in children)
        {
            var isMatchSubject = unwrapped is BoundMatch match && ReferenceEquals(child, match.Subject);
            RefuseEffectfulCallsInValue(child, host, position, underTest, hir, functionsByName,
                matchSubject: isMatchSubject && ((BoundMatch)unwrapped).Handled is not null,
                inVerifyRow: inVerifyRow,
                unhandledMatchSubject: isMatchSubject && ((BoundMatch)unwrapped).Handled is null);
        }
    }

    private bool CallsTheFunctionUnderTest(
        BoundNode node, BoundFunctionDecl? applied, BoundFunctionDecl? underTest, BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> functionsByName) =>
        applied is not null
        || (underTest is not null && node is BoundCall call && CallSiteOf(call, hir) is { } site
            && ResolveCallee(site.Qualifier, site.Name, functionsByName, out var declaringModule) is { } callee
            && string.Equals(callee.Name, underTest.Name, StringComparison.Ordinal)
            && string.Equals(declaringModule, hir.Name, StringComparison.Ordinal));

    private void RefuseEffectfulCallsInTransitionChecks(
        BoundTransitions? transitions, string owner, BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> functionsByName)
    {
        if (transitions is null) return;
        var calls = TransitionTargets.CallsBy(hir);
        foreach (var assignment in transitions.InitRecord ?? [])
            RefuseEffectfulCallsInCheck(assignment.Value, null, anyRejection: true,
                $"The `init` of {owner}", hir, functionsByName, matchSubject: false,
                clause: "its record", why: ValueWhy);
        foreach (var entry in transitions.Entries)
        {
            var entryHost = $"Transition '{entry.Name}' of {owner}";
            foreach (var arrow in entry.Arrows)
                RefuseEffectfulCallsInArrow(arrow, entryHost, hir, functionsByName, calls);
            if (entry.Clauses is { } clauses)
                RefuseEffectfulCallsInArrow(clauses, entryHost, hir, functionsByName, calls);
            if (entry.OtherwiseRejects is { } otherwise)
                RefuseEffectfulCallsInCheck(otherwise, null, anyRejection: true, entryHost, hir, functionsByName,
                    matchSubject: false, clause: "its rejection", why: ValueWhy);
        }
        foreach (var fact in transitions.Handles.SelectMany(group => group.Facts))
        {
            var factHost = $"Fact '{fact.Name}' of {owner}";
            foreach (var arrow in fact.Arrows)
                RefuseEffectfulCallsInArrow(arrow, factHost, hir, functionsByName, calls);
        }
    }

    private void RefuseEffectfulCallsInArrow(
        BoundTransitionArrow arrow, string host, BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> functionsByName, Func<BoundExpr, bool> calls)
    {
        if (arrow.Guard is { } guard)
            RefuseEffectfulCallsInCheck(guard, null, anyRejection: true,
                host, hir, functionsByName, matchSubject: false,
                clause: "a `when` guard");
        RefuseEffectfulCallsInChecks(arrow.Checks, null, host, hir, functionsByName);
        RefuseEffectfulCallsInRejections(arrow.Checks, host, hir, functionsByName);
        IEnumerable<BoundNode> code = arrow.Target is null ? []
            : HirBinder.Unwrap(arrow.Target) is BoundCall targetCall
              && HirBinder.Unwrap(targetCall.Callee).IsWrittenName
              && !calls(targetCall)
                ? targetCall.Arguments
                : [arrow.Target];
        foreach (var value in code)
            RefuseEffectfulCallsInCheck(value, null, anyRejection: true,
                host, hir, functionsByName, matchSubject: false,
                clause: "a target's payload", why: ValueWhy);
        foreach (var value in arrow.Events)
            RefuseEffectfulCallsInCheck(value, null, anyRejection: true,
                host, hir, functionsByName, matchSubject: false,
                clause: "an event payload", why: ValueWhy);
        foreach (var update in arrow.Updates)
            RefuseEffectfulCallsInCheck(update.Value, null, anyRejection: true,
                host, hir, functionsByName, matchSubject: false,
                clause: "a `with` update", why: ValueWhy);
    }

    private const string PreconditionWhy =
        "which is a precondition and cannot carry the call's effect; bind the call in the body and test its value there";

    private const string ValueWhy =
        "which is lowered as a value and cannot carry the call's effect; call a function that neither rejects nor emits";

    private void RefuseEffectfulCallsInChecks(
        ImmutableArray<BoundCheck> checks, BoundFunctionDecl? caller, string host, BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> functionsByName)
    {
        foreach (var check in checks)
        {
            RefuseEffectfulCallsInCheck(check.Condition, caller, anyRejection: caller?.RejectsName is null,
                host, hir, functionsByName, matchSubject: false);
        }
    }

    /// <summary>The rejection of a record's, an alias's or an arrow's check is lowered as a value.</summary>
    private void RefuseEffectfulCallsInRejections(
        ImmutableArray<BoundCheck> checks, string host, BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> functionsByName)
    {
        foreach (var check in checks)
            RefuseEffectfulCallsInCheck(check.Rejects, null, anyRejection: true, host, hir, functionsByName,
                matchSubject: false, clause: "its rejection", why: ValueWhy);
    }

    private void RefuseEffectfulCallsInCheck(
        BoundNode node, BoundFunctionDecl? caller, bool anyRejection, string host, BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> functionsByName, bool matchSubject,
        string clause = "a `check` clause", string why = PreconditionWhy, bool unhandledMatchSubject = false)
    {
        var unwrapped = node is BoundExpr expr ? HirBinder.Unwrap(expr) : node;
        if (unwrapped is BoundCall call
            && EffectOf(call, caller, hir, functionsByName, matchSubject, anyRejection) is { } effect)
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.EffectfulCallInCheckClause,
                $"{host} calls {effect.Description} in {clause}, {why}"
                + (unhandledMatchSubject && effect.MatchLimit is { } limit ? "; " + limit : ""),
                DiagnosticSeverity.Error,
                call.Location));
        }
        foreach (var child in HirWalk.EvaluatedChildren(unwrapped))
        {
            var isMatchSubject = unwrapped is BoundMatch match && ReferenceEquals(child, match.Subject);
            RefuseEffectfulCallsInCheck(child, caller, anyRejection, host, hir, functionsByName,
                matchSubject: isMatchSubject && ((BoundMatch)unwrapped).Handled is not null,
                clause, why,
                unhandledMatchSubject: isMatchSubject && ((BoundMatch)unwrapped).Handled is null);
        }
    }

    private void WalkStatementContext(
        BoundBlock block, BoundFunctionDecl? caller, string host, BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> functionsByName)
    {
        foreach (var statement in block.Statements)
            WalkStatement(statement, caller, host, hir, functionsByName);
        if (block.Result is not null)
            WalkStatement(block.Result, caller, host, hir, functionsByName);
    }

    private void WalkStatement(
        BoundNode statement, BoundFunctionDecl? caller, string host, BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> functionsByName)
    {
        var unwrapped = statement is BoundExpr expr ? HirBinder.Unwrap(expr) : statement;
        switch (unwrapped)
        {
            case BoundIf ifs:
                Walk(ifs.Condition, null, caller, host, hir, functionsByName);
                WalkStatementContext(ifs.Then, caller, host, hir, functionsByName);
                if (ifs.Else is not null)
                    WalkStatementContext(ifs.Else, caller, host, hir, functionsByName);
                return;
            case BoundMatch match when BodyFlow.IsStatementShaped(match):
                WalkStatementMatch(match, caller, host, hir, functionsByName);
                return;
            case BoundExpressionStatement { Expression: var inner }
                when HirBinder.Unwrap(inner) is BoundMatch match && BodyFlow.IsStatementShaped(match):
                WalkStatementMatch(match, caller, host, hir, functionsByName);
                return;
            case BoundBlock { Form: BoundBlockForm.Block } nestedBlock:
                WalkStatementContext(nestedBlock, caller, host, hir, functionsByName);
                return;
            case BoundBlock { Form: BoundBlockForm.Statement, Statements: [var single] }:
                WalkStatement(single, caller, host, hir, functionsByName);
                return;
            case BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } exprResult }:
                WalkStatement(exprResult, caller, host, hir, functionsByName);
                return;
            default:
                Walk(unwrapped, null, caller, host, hir, functionsByName);
                return;
        }
    }

    private void WalkStatementMatch(
        BoundMatch match, BoundFunctionDecl? caller, string host, BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> functionsByName)
    {
        Walk(match.Subject, null, caller, host, hir, functionsByName,
            matchSubject: match.Handled is not null);
        foreach (var arm in match.Arms)
        {
            if (arm.Guard is not null)
                Walk(arm.Guard, "a match guard", caller, host, hir, functionsByName);
            WalkStatement(arm.Body, caller, host, hir, functionsByName);
        }
    }

    private void Walk(
        BoundNode node, string? position, BoundFunctionDecl? caller, string host, BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> functionsByName, bool matchSubject = false)
    {
        var unwrapped = node is BoundExpr expr ? HirBinder.Unwrap(expr) : node;
        if (unwrapped is BoundCall call && position is not null)
        {
            var effect = EffectOf(call, caller, hir, functionsByName, matchSubject);
            if (effect is not null)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.EffectfulCallInConditionalPosition,
                    $"{host} calls {effect.Description} in {position}, which runs only on some paths; "
                    + (position == LambdaBody
                        ? "a callback runs once per element, or not at all, and has no channel for the effect; "
                          + (effect is { Emits: false, MatchLimit: null }
                              ? "handle the rejection with a `match` on the call"
                              : "call a function that neither rejects nor emits")
                        : "write it as an `if` or `match` statement, or bind the call with `let` before "
                          + "the expression, which runs it on every path"),
                    DiagnosticSeverity.Error,
                    call.Location));
            }
        }

        foreach (var (child, conditional) in ConditionalEdges(unwrapped))
        {
            var childPosition = conditional ? PositionName(unwrapped, child) : position;
            Walk(child, childPosition, caller, host, hir, functionsByName,
                matchSubject: unwrapped is BoundMatch match && match.Handled is not null && ReferenceEquals(child, match.Subject));
        }
    }

    private static IEnumerable<(BoundNode Child, bool Conditional)> ConditionalEdges(BoundNode node)
    {
        switch (node)
        {
            case BoundConditional ife:
                yield return (ife.Condition, false);
                yield return (ife.Then, true);
                yield return (ife.Else, true);
                break;
            case BoundMatch match:
                yield return (match.Subject, false);
                foreach (var arm in match.Arms)
                {
                    if (arm.Guard is not null) yield return (arm.Guard, true);
                    yield return (arm.Body, true);
                }
                break;
            case BoundBinary { Operator: "&&" or "||" } chain:
                yield return (chain.Left, false);
                yield return (chain.Right, true);
                break;
            case BoundLambda lambda:
                yield return (lambda.Body, true);
                break;
            case BoundTable table:
                foreach (var input in table.Inputs) yield return (input, false);
                foreach (var row in table.Rows) yield return (row.Result, true);
                break;
            default:
                foreach (var child in HirWalk.EvaluatedChildren(node))
                    yield return (child, false);
                break;
        }
    }

    private const string LambdaBody = "a lambda body";

    private static string PositionName(BoundNode parent, BoundNode child) => parent switch
    {
        BoundConditional => "a `? :` conditional branch",
        BoundMatch match when match.Arms.Any(arm => ReferenceEquals(arm.Guard, child)) => "a match guard",
        BoundMatch => "a `match` expression arm",
        BoundBinary chain => $"the right operand of `{chain.Operator}`",
        BoundLambda => LambdaBody,
        BoundTable => "a decision-table row",
        _ => "a conditional position",
    };

    private sealed record CallEffect(string Description, string? MatchLimit = null, bool Emits = false);

    private CallEffect? EffectOf(
        BoundNode node, BoundFunctionDecl? caller, BoundModule hir,
        Dictionary<string, FunctionDeclarationSyntax> functionsByName, bool matchSubject, bool anyRejection = false,
        BoundFunctionDecl? applied = null, bool handlesEmits = false)
    {
        var unwrapped = node is BoundExpr expr ? HirBinder.Unwrap(expr) : node;
        if (unwrapped is BoundCall { View: CallExpressionSyntax conversion } && _conversions is not null && _conversions.TryGetValue(conversion, out var member))
        {
            return !matchSubject
                   && (anyRejection
                       || (caller is not null
                           && TemporalRejection.IsCarriedBy(member.Rejects, ChannelsOf(caller, hir.Name))))
                ? new CallEffect($"{TemporalRejection.Describe(member)} (which rejects '{member.Rejects}')")
                : null;
        }

        var callerRejects = caller?.EffectiveRejects?.Head;
        FunctionDeclarationSyntax? callee = null;
        string calleeName;
        string? calleeRejects;
        string? declaringModule;
        string written;
        SyntaxNode? spelling = null;
        if (applied is not null)
        {
            calleeName = applied.Name;
            calleeRejects = applied.EffectiveRejects?.Head;
            declaringModule = hir.Name;
            written = "it";
        }
        else if (unwrapped is BoundCall call && CallSiteOf(call, hir) is { } site)
        {
            callee = ResolveCallee(site.Qualifier, site.Name, functionsByName, out declaringModule);
            if (callee is null)
                return null;
            calleeName = callee.Name ?? "";
            calleeRejects = ExternContracts.GetEffectiveRejects(callee)?.Head;
            written = site.Qualifier is null ? site.Name : site.Qualifier + "." + site.Name;
            if (!site.OnReceiver) spelling = HirBinder.Unwrap(call.Callee).Syntax;
        }
        else
            return null;

        var propagatesRejection = calleeRejects is not null
            && !matchSubject
            && (anyRejection
                || (callerRejects is not null
                    && IncompatibleChannel(callerRejects, calleeRejects, declaringModule) is null));
        // RejectionSites.WhyNoHandlingForm owns whether a match handles this call.
        // A receiver call's spelling names no function, so the function it applies answers for it.
        var emits = !handlesEmits && (spelling is null
            ? hir.Analysis.FunctionEmits(declaringModule ?? hir.Name, calleeName)
            : hir.Analysis.CallEmits(spelling));
        // The whole clause, `E | Late`, where the first channel's name would hide the rest.
        var calleeChannels = applied is not null
            ? ChannelsOf(applied, declaringModule)
            : ChannelsOf(callee!, declaringModule);
        var rejected = propagatesRejection && calleeChannels.Spelling is { Length: > 0 } clause
            ? clause
            : calleeRejects;

        var description = (propagatesRejection, emits) switch
        {
            (true, true) => $"'{written}' (which rejects '{rejected}' and emits)",
            (true, false) => $"'{written}' (which rejects '{rejected}')",
            (false, true) => $"'{written}' (which emits)",
            _ => null,
        };
        if (description is null)
            return null;
        string? matchLimit = applied is not null
            ? applied.EffectiveRejects is not null && calleeChannels.Groups.Count > 1
                ? RejectionSites.Describe(NoHandlingForm.SeveralOwners)
                : null
            : hir.Analysis.DomainsOfModule(declaringModule ?? hir.Name) is { } calleeScope
                ? RejectionSites.Describe(RejectionSites.WhyNoHandlingForm(callee!, calleeScope))
                : null;
        return new CallEffect(description, matchLimit, emits);
    }
}
