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
/// call the caller cannot carry is already <see cref="DiagnosticCodes.UnhandledRejection"/>
/// or <see cref="DiagnosticCodes.IncompatibleRejection"/>, and a
/// call marked as the handling form is not propagated wherever it sits
/// (<see cref="RejectionSites.WhyNoHandlingForm"/>).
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
            var rejects = ExternContracts.GetEffectiveRejects(func);
            foreach (var check in func.Checks)
                if (rejects is null)
                    RefuseEffectfulCallsInCheck(check.RejectsExpr, null, anyRejection: false,
                        host, module, functionsByName, matchSubject: false, clause: "a clause-free check's rejection", why: ValueWhy);
                else
                    WalkStatement(new RejectStatement(check.RejectsExpr, check.Location),
                        rejects, host, module, functionsByName);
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

        foreach (var decl in module.Declarations)
            RefuseEffectfulCallsInSpecification(decl, module, functionsByName);
    }

    /// <summary>
    /// A <c>verify</c> row and an <c>example</c> value are lowered as values,
    /// with no channel and no intents, so a rejecting or emitting call there is
    /// refused at the call, outside the handling form. In a function's rows the
    /// subject keyword applied is a call to the function
    /// (<see cref="SubjectApplicationLowerer.AppliedFunction"/>).
    /// </summary>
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
                    decl as FunctionDecl, module, functionsByName, matchSubject: false);
        foreach (var root in Binding.ExpressionRootEnumerator.ExampleValueRoots(decl))
            RefuseEffectfulCallsInValue(root.Node, $"An `example` value of '{name}'", "an example value",
                null, module, functionsByName, matchSubject: false);
    }

    private void RefuseEffectfulCallsInValue(
        AstNode node, string host, string position, FunctionDecl? underTest, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName, bool matchSubject, bool unhandledMatchSubject = false)
    {
        var applied = SubjectApplicationLowerer.AppliedFunction(node, underTest);
        if (EffectOf(node, null, module, functionsByName, matchSubject, anyRejection: true, applied) is { } effect)
        {
            var rejectsRow = CallsTheFunctionUnderTest(node, applied, underTest, module, functionsByName)
                             && ExternContracts.GetEffectiveRejects(underTest!) is not null
                ? "; to test that it rejects, write a `rejects` row"
                : "";
            _diagnostics.Add(new Diagnostic(
                DiagnosticCodes.EffectfulCallInCheckClause,
                $"{host} calls {effect.Description}; {position} has no channel for a rejection or an intent; "
                + "write the value the call returns, or a `match` over it (§4.2) when it rejects on one "
                + "owner and does not emit" + rejectsRow
                + (unhandledMatchSubject && effect.MatchLimit is { } limit ? "; " + limit : ""),
                DiagnosticSeverity.Error,
                node.Location));
        }
        IEnumerable<AstNode> children = applied is not null && node is CallExpr call
            ? call.Arguments
            : AstWalk.EvaluatedChildren(node);
        foreach (var child in children)
            RefuseEffectfulCallsInValue(child, host, position, underTest, module, functionsByName,
                matchSubject: node is MatchExpr { Handling: not null } match && ReferenceEquals(child, match.Subject),
                unhandledMatchSubject: node is MatchExpr { Handling: null } unhandled && ReferenceEquals(child, unhandled.Subject));
    }

    /// <summary>The row calls the function it tests, spelled <c>it</c> or by that function's name.</summary>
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
        // A block's `init { … }` (#744) is the `Initial` value, which takes no
        // fact and carries no channel whatever its groups declare, so it
        // stays total: an effectful call there is refused as in a `with`.
        foreach (var assignment in transitions.InitRecord ?? [])
            RefuseEffectfulCallsInCheck(assignment.Value, null, anyRejection: true,
                $"The `init` of {owner}", module, functionsByName, matchSubject: false,
                clause: "its record", why: ValueWhy);
        foreach (var entry in transitions.Entries)
            RefuseEffectfulCallsInArrows(entry, $"Transition '{entry.Name}' of {owner}", module, functionsByName);
        // A fact (#744) is lowered as a command's arrows are, inside the
        // block's `Apply`, so each of its positions answers the same way.
        foreach (var fact in transitions.Handles.SelectMany(group => group.Facts))
            RefuseEffectfulCallsInArrows(fact, $"Fact '{fact.Name}' of {owner}", module, functionsByName);
    }

    /// <summary>
    /// Every position of a transition's arrows lowers as an expression with
    /// no statement of its own: a <c>when</c> guard and a <c>check</c> as
    /// predicates, a <c>with</c> update and a target's payload as values in
    /// the arm that builds the next state. None can hoist a call ahead of it,
    /// and an arrow carries no channel a callee's rejection could take, so an
    /// effectful call anywhere in one is refused at the call.
    /// </summary>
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
            // A target that builds a state calls nothing at its head, whatever
            // function shares the state's name: only its payload is code
            // (#744; Codex 4408041126). A target that calls a function, as
            // the typed table resolved its head, is code whole.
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
        string clause = "a `check` clause", string why = PreconditionWhy, bool unhandledMatchSubject = false)
    {
        if (node is CallExpr call
            && EffectOf(call, callerRejects, module, functionsByName, matchSubject, anyRejection) is { } effect)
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
            RefuseEffectfulCallsInCheck(child, callerRejects, anyRejection, host, module, functionsByName,
                matchSubject: node is MatchExpr { Handling: not null } match && ReferenceEquals(child, match.Subject),
                clause, why,
                unhandledMatchSubject: node is MatchExpr { Handling: null } unhandled && ReferenceEquals(child, unhandled.Subject));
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

    private sealed record CallEffect(string Description, string? MatchLimit = null);

    /// <summary>
    /// How the lowering would describe the call it propagates, or null when it
    /// would not propagate this call at all. With <paramref name="anyRejection"/>
    /// a callee rejecting on any channel counts, for a host that carries none.
    /// <paramref name="applied"/> is the function a row's <c>it</c> applies.
    /// </summary>
    private CallEffect? EffectOf(
        AstNode node, TypeRef? callerRejects, ModuleDecl module,
        Dictionary<string, FunctionDecl> functionsByName, bool matchSubject, bool anyRejection = false,
        FunctionDecl? applied = null)
    {
        // A civil conversion the caller's channel carries (#797), or, with
        // `anyRejection`, any rejecting conversion where the position carries
        // no channel: a `with` value or a declaration's `check` lowers it as a
        // plain value, which the host refused (TRULIC0001).
        if (node is CallExpr conversion && _conversions is not null && _conversions.TryGetValue(conversion, out var member))
        {
            return !matchSubject
                   && (anyRejection
                       || (callerRejects is not null
                           && string.Equals(callerRejects.Name, member.Rejects, StringComparison.Ordinal)))
                ? new CallEffect($"{TemporalRejection.Describe(member)} (which rejects '{member.Rejects}')")
                : null;
        }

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
        var emits = _activeAnalysis!.CallEmits(spelling);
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
            _activeAnalysis.DomainsOfModule(declaringModule ?? module.Name) is { } calleeScope
                ? RejectionSites.Describe(RejectionSites.WhyNoHandlingForm(callee, emits, calleeScope))
                : null);
    }
}
