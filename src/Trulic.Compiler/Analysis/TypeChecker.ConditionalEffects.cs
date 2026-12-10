using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public sealed partial class TypeChecker
{
    private void CheckEffectfulCallsInConditionalPositions(ModuleDecl module)
    {
        var functionsByName = RejectionSites.IndexModuleFunctions(module);

        foreach (var func in module.Declarations.OfType<FunctionDecl>())
        {
            var host = $"Function '{func.Name}'";
            RefuseEffectfulCallsInChecks(func.Checks, func, host, module, functionsByName);
            var rejects = ExternContracts.GetEffectiveRejects(func);
            foreach (var check in func.Checks)
                if (rejects is null)
                    RefuseEffectfulCallsInCheck(check.RejectsExpr, null, anyRejection: false,
                        host, module, functionsByName, matchSubject: false, clause: "a clause-free check's rejection", why: ValueWhy);
                else
                    WalkStatement(new RejectStatement(check.RejectsExpr, check.Location),
                        func, host, module, functionsByName);
            if (func.Body is null) continue;
            WalkStatementContext(func.Body, func, host, module, functionsByName);
        }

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

        foreach (var decl in module.Declarations)
            RefuseEffectfulCallsInSpecification(decl, module, functionsByName);
    }

    private void RefuseEffectfulCallsInSpecification(
        AstNode decl, ModuleDecl module, Dictionary<string, FunctionDecl> functionsByName)
    {
        var name = decl switch
        {
            FunctionDecl function => function.Name,
            TypeAliasDecl alias => alias.Name,
            ShapeDecl shape => shape.Name,
            EntityDecl entity => entity.Name,
            UnionDecl union => union.Name,
            _ => null,
        };
        if (name is null) return;
        foreach (var root in Binding.ExpressionRootEnumerator.EmittedSpecificationRoots(decl))
            foreach (var value in root.PayloadOnly ? AstWalk.EvaluatedChildren(root.Node) : [root.Node])
                RefuseEffectfulCallsInValue(value, $"A `verify` row of '{name}'", "a row",
                    decl as FunctionDecl, module, functionsByName, matchSubject: false, inVerifyRow: true);
        foreach (var root in Binding.ExpressionRootEnumerator.ExampleValueRoots(decl))
            RefuseEffectfulCallsInValue(root.Node, $"An `example` value of '{name}'", "an example value",
                null, module, functionsByName, matchSubject: false, inVerifyRow: false);
    }

    private void RefuseEffectfulCallsInValue(
        AstNode node, string host, string position, FunctionDecl? underTest, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName, bool matchSubject, bool inVerifyRow,
        bool unhandledMatchSubject = false)
    {
        var applied = SubjectApplicationLowerer.AppliedFunction(node, underTest);
        if (EffectOf(node, null, module, functionsByName, matchSubject, anyRejection: true, applied,
                handlesEmits: inVerifyRow && matchSubject) is { } effect)
        {
            var rejectsRow = CallsTheFunctionUnderTest(node, applied, underTest, module, functionsByName)
                             && ExternContracts.GetEffectiveRejects(underTest!) is not null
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
                node.Location));
        }
        IEnumerable<AstNode> children = applied is not null && node is CallExpr call
            ? call.Arguments
            : AstWalk.EvaluatedChildren(node);
        foreach (var child in children)
            RefuseEffectfulCallsInValue(child, host, position, underTest, module, functionsByName,
                matchSubject: node is MatchExpr match && HandlingOf(match) is not null && ReferenceEquals(child, match.Subject),
                inVerifyRow: inVerifyRow,
                unhandledMatchSubject: node is MatchExpr unhandled && HandlingOf(unhandled) is null && ReferenceEquals(child, unhandled.Subject));
    }

    private bool CallsTheFunctionUnderTest(
        AstNode node, FunctionDecl? applied, FunctionDecl? underTest, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName) =>
        applied is not null
        || (underTest is not null && node is CallExpr call && CalleeSpelling(call) is { } site
            && ResolveCallee(site.Qualifier, site.Name, functionsByName, out var declaringModule) is { } callee
            && string.Equals(callee.Name, underTest.Name, StringComparison.Ordinal)
            && string.Equals(declaringModule, module.Name, StringComparison.Ordinal));

    private void RefuseEffectfulCallsInTransitionChecks(
        TransitionsBlock? transitions, string owner, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName)
    {
        if (transitions is null) return;
        foreach (var assignment in transitions.InitRecord ?? [])
            RefuseEffectfulCallsInCheck(assignment.Value, null, anyRejection: true,
                $"The `init` of {owner}", module, functionsByName, matchSubject: false,
                clause: "its record", why: ValueWhy);
        foreach (var entry in transitions.Entries)
            RefuseEffectfulCallsInArrows(entry, $"Transition '{entry.Name}' of {owner}", module, functionsByName);
        foreach (var fact in transitions.Handles.SelectMany(group => group.Facts))
            RefuseEffectfulCallsInArrows(fact, $"Fact '{fact.Name}' of {owner}", module, functionsByName);
    }

    private void RefuseEffectfulCallsInArrows(
        TransitionEntry entry, string host, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName)
    {
        var calls = TransitionTargets.CallsBy(_activeAnalysis!);
        foreach (var arrow in entry.Arrows)
        {
            if (arrow.Guard is { } guard)
                RefuseEffectfulCallsInCheck(guard, null, anyRejection: true,
                    host, module, functionsByName, matchSubject: false,
                    clause: "a `when` guard");
            RefuseEffectfulCallsInChecks(arrow.Checks, null, host, module, functionsByName);
            IReadOnlyList<AstNode> code = arrow.TargetVariant switch
            {
                null => [],
                CallExpr { Target: IdentifierExpr or QualifiedIdentifierExpr } built when !calls(built) => built.Arguments,
                { } whole => [whole],
            };
            foreach (var value in code)
                RefuseEffectfulCallsInCheck(value, null, anyRejection: true,
                    host, module, functionsByName, matchSubject: false,
                    clause: "a target's payload", why: ValueWhy);
            foreach (var update in arrow.WithUpdates)
                RefuseEffectfulCallsInCheck(update.Value, null, anyRejection: true,
                    host, module, functionsByName, matchSubject: false,
                    clause: "a `with` update", why: ValueWhy);
        }
    }

    private const string PreconditionWhy =
        "which is a precondition and cannot carry the call's effect; bind the call in the body and test its value there";

    private const string ValueWhy =
        "which is lowered as a value and cannot carry the call's effect; call a function that neither rejects nor emits";

    private void RefuseEffectfulCallsInChecks(
        IReadOnlyList<CheckClause> checks, FunctionDecl? caller, string host, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName)
    {
        foreach (var check in checks)
        {
            RefuseEffectfulCallsInCheck(check.Condition, caller, anyRejection: caller?.Rejects is null,
                host, module, functionsByName, matchSubject: false);
        }
    }

    private void RefuseEffectfulCallsInCheck(
        AstNode node, FunctionDecl? caller, bool anyRejection, string host, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName, bool matchSubject,
        string clause = "a `check` clause", string why = PreconditionWhy, bool unhandledMatchSubject = false)
    {
        if (node is CallExpr call
            && EffectOf(call, caller, module, functionsByName, matchSubject, anyRejection) is { } effect)
        {
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.EffectfulCallInCheckClause,
                $"{host} calls {effect.Description} in {clause}, {why}"
                + (unhandledMatchSubject && effect.MatchLimit is { } limit ? "; " + limit : ""),
                DiagnosticSeverity.Error,
                call.Location));
        }
        foreach (var child in AstWalk.EvaluatedChildren(node))
        {
            RefuseEffectfulCallsInCheck(child, caller, anyRejection, host, module, functionsByName,
                matchSubject: node is MatchExpr match && HandlingOf(match) is not null && ReferenceEquals(child, match.Subject),
                clause, why,
                unhandledMatchSubject: node is MatchExpr unhandled && HandlingOf(unhandled) is null && ReferenceEquals(child, unhandled.Subject));
        }
    }

    private static (string? Qualifier, string Name)? CalleeSpelling(CallExpr call) => call.Target switch
    {
        IdentifierExpr id => (null, id.Name),
        QualifiedIdentifierExpr { Parts.Count: >= 2 } qid
            => (string.Join(".", qid.Parts.Take(qid.Parts.Count - 1)), qid.Parts[qid.Parts.Count - 1]),
        _ => null,
    };

    private void WalkStatementContext(
        Block block, FunctionDecl? caller, string host, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName)
    {
        foreach (var statement in block.Statements)
            WalkStatement(statement, caller, host, module, functionsByName);
        if (block.TrailingExpr is not null)
            WalkStatement(block.TrailingExpr, caller, host, module, functionsByName);
    }

    private void WalkStatement(
        AstNode statement, FunctionDecl? caller, string host, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName)
    {
        switch (statement)
        {
            case IfStatement ifs:
                Walk(ifs.Condition, null, caller, host, module, functionsByName);
                WalkStatementContext(ifs.ThenBlock, caller, host, module, functionsByName);
                if (ifs.ElseBlock is not null)
                    WalkStatementContext(ifs.ElseBlock, caller, host, module, functionsByName);
                return;
            case MatchExpr match when BlockReturnSemantics.IsStatementShaped(match):
                WalkStatementMatch(match, caller, host, module, functionsByName);
                return;
            case ExprStatement { Expression: MatchExpr match } when BlockReturnSemantics.IsStatementShaped(match):
                WalkStatementMatch(match, caller, host, module, functionsByName);
                return;
            default:
                Walk(statement, null, caller, host, module, functionsByName);
                return;
        }
    }

    private void WalkStatementMatch(
        MatchExpr match, FunctionDecl? caller, string host, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName)
    {
        Walk(match.Subject, null, caller, host, module, functionsByName,
            matchSubject: HandlingOf(match) is not null);
        foreach (var arm in match.Arms)
        {
            if (arm.Guard is not null)
                Walk(arm.Guard, "a match guard", caller, host, module, functionsByName);
            if (arm.Body is Block armBlock)
                WalkStatementContext(armBlock, caller, host, module, functionsByName);
            else
                WalkStatement(arm.Body, caller, host, module, functionsByName);
        }
    }

    private void Walk(
        AstNode node, string? position, FunctionDecl? caller, string host, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName, bool matchSubject = false)
    {
        if (node is CallExpr call && position is not null)
        {
            var effect = EffectOf(call, caller, module, functionsByName, matchSubject);
            if (effect is not null)
            {
                _diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.EffectfulCallInConditionalPosition,
                    $"{host} calls {effect.Description} in {position}, which runs only on some paths; "
                    + "write the `if` or `match` as a statement, or bind the call with `let` before "
                    + "the expression, which runs it on every path",
                    DiagnosticSeverity.Error,
                    call.Location));
            }
        }

        foreach (var (child, conditional) in AstWalk.ConditionalEdges(node))
        {
            var childPosition = conditional ? PositionName(node, child) : position;
            Walk(child, childPosition, caller, host, module, functionsByName,
                matchSubject: node is MatchExpr match && HandlingOf(match) is not null && ReferenceEquals(child, match.Subject));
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

    private sealed record CallEffect(string Description, string? MatchLimit = null);

    private CallEffect? EffectOf(
        AstNode node, FunctionDecl? caller, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName, bool matchSubject, bool anyRejection = false,
        FunctionDecl? applied = null, bool handlesEmits = false)
    {
        if (node is CallExpr conversion && _conversions is not null && _conversions.TryGetValue(conversion, out var member))
        {
            return !matchSubject
                   && (anyRejection
                       || (caller is not null
                           && TemporalRejection.IsCarriedBy(member.Rejects, ChannelsOf(caller, module.Name))))
                ? new CallEffect($"{TemporalRejection.Describe(member)} (which rejects '{member.Rejects}')")
                : null;
        }

        var callerRejects = caller is null ? null : ExternContracts.GetEffectiveRejects(caller);
        FunctionDecl? callee;
        string? declaringModule;
        string written;
        AstNode spelling;
        if (applied is not null)
        {
            (callee, declaringModule, written) = (applied, module.Name, "it");
            // CallEmits matches a spelling by name, so the function's own name answers for it.
            spelling = new IdentifierExpr(applied.Name, node.Location);
        }
        else if (node is CallExpr call && CalleeSpelling(call) is { } site)
        {
            callee = ResolveCallee(site.Qualifier, site.Name, functionsByName, out declaringModule);
            written = site.Qualifier is null ? site.Name : site.Qualifier + "." + site.Name;
            spelling = call.Target;
        }
        else
            return null;
        if (callee is null)
            return null;

        var calleeRejects = ExternContracts.GetEffectiveRejects(callee);
        var propagatesRejection = calleeRejects is not null
            && !matchSubject
            && (anyRejection
                || (callerRejects is not null
                    && IncompatibleChannel(callerRejects, calleeRejects, declaringModule) is null));
        // RejectionSites.WhyNoHandlingForm owns whether a match handles this call.
        var emits = !handlesEmits && _activeAnalysis!.CallEmits(spelling);
        // The whole clause, `E | Late`, where the first channel's name would hide the rest.
        var rejected = propagatesRejection && ChannelsOf(callee, declaringModule).Spelling is { Length: > 0 } clause
            ? clause
            : calleeRejects?.Name;

        var description = (propagatesRejection, emits) switch
        {
            (true, true) => $"'{written}' (which rejects '{rejected}' and emits)",
            (true, false) => $"'{written}' (which rejects '{rejected}')",
            (false, true) => $"'{written}' (which emits)",
            _ => null,
        };
        return description is null ? null : new CallEffect(description,
            _activeAnalysis!.DomainsOfModule(declaringModule ?? module.Name) is { } calleeScope
                ? RejectionSites.Describe(RejectionSites.WhyNoHandlingForm(callee, calleeScope))
                : null);
    }
}
