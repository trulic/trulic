using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class SubjectApplicationLowerer
{
    public static ModuleDecl LowerModuleForProperties(ModuleDecl module) =>
        LowerModule(module, fn => loc => new IdentifierExpr(fn.Name, loc), includeClaims: true, labelsCapabilities: false);

    public static ModuleDecl LowerModuleForEmission(ModuleDecl module, string functionsClass) =>
        LowerModule(
            module,
            fn => loc => new QualifiedIdentifierExpr(new[] { functionsClass, fn.Name }, loc),
            includeClaims: false,
            labelsCapabilities: true);

    private static ModuleDecl LowerModule(
        ModuleDecl module,
        Func<FunctionDecl, Func<SourceLocation, AstNode>> makeTarget,
        bool includeClaims,
        bool labelsCapabilities)
    {
        var declarations = module.Declarations
            .Select(d => d is FunctionDecl fn ? LowerFunction(fn, makeTarget(fn), includeClaims, labelsCapabilities) : d)
            .ToList();
        return module with { Declarations = declarations };
    }

    private static FunctionDecl LowerFunction(
        FunctionDecl fn, Func<SourceLocation, AstNode> mk, bool includeClaims, bool labelsCapabilities)
    {
        var claimBlocks = includeClaims && fn.ForallBlocks.Count > 0;
        if (fn.VerifyBlocks.Count == 0 && !claimBlocks)
            return fn;

        var subject = new Subject(fn, mk, labelsCapabilities);
        var verifyBlocks = fn.VerifyBlocks
            .Select(b => b with { Assertions = b.Assertions.Select(a => Lower(a, subject)).ToList() })
            .ToList();

        if (!includeClaims)
            return fn with { VerifyBlocks = verifyBlocks };

        return fn with
        {
            VerifyBlocks = verifyBlocks,
            ForallBlocks = fn.ForallBlocks
                .Select(p => p with { Assertions = p.Assertions.Select(a => Lower(a, subject)).ToList() }).ToList(),
        };
    }

    private sealed record Subject(FunctionDecl UnderTest, Func<SourceLocation, AstNode> Make, bool LabelsCapabilities = false);

    internal static VerifyAssertion Lower(
        VerifyAssertion assertion, FunctionDecl underTest, Func<SourceLocation, AstNode> makeTarget) =>
        Lower(assertion, new Subject(underTest, makeTarget));

    private static VerifyAssertion Lower(VerifyAssertion assertion, Subject mk)
    {
        var inputs = assertion.Inputs.Select(i => Rewrite(i, mk)).ToList();
        var expected = LowerExpectation(assertion.Expected, mk);
        return assertion with { Inputs = inputs, Expected = expected };
    }

    internal static bool ContainsIt(VerifyAssertion assertion) =>
        assertion.Inputs.Any(ContainsIt) || ExpectationContainsIt(assertion.Expected);

    private static VerifyExpectation LowerExpectation(VerifyExpectation e, Subject mk)
    {
        return e with
        {
            EqualityValue = e.EqualityValue is null ? null : Rewrite(e.EqualityValue, mk),
            RejectsValue = e.RejectsValue is null ? null : Rewrite(e.RejectsValue, mk),
            EmitsValues = e.EmitsValues?.Select(v => Rewrite(v, mk)).ToList(),
            PatternItems = e.PatternItems?.Select(p => LowerPatternItem(p, mk)).ToList(),
        };
    }

    private static VerifyPatternItem LowerPatternItem(VerifyPatternItem item, Subject mk) =>
        item with
        {
            Field = item.Field is null ? null : (FieldAssignment)Rewrite(item.Field, mk),
            Predicate = item.Predicate is null ? null : Rewrite(item.Predicate, mk),
        };

    internal static FunctionDecl? AppliedFunction(AstNode node, FunctionDecl? underTest) =>
        underTest is not null
        && (node is CallExpr { Target: ItExpr } || (node is ItExpr && underTest.Params.Count == 0))
            ? underTest
            : null;

    private static List<AstNode> WithCapabilities(List<AstNode> written, FunctionDecl underTest, SourceLocation at)
    {
        var arguments = new List<AstNode>(written.Count);
        for (var i = 0; i < written.Count; i++)
            arguments.Add(HirTyping.PositionalRowSlot(underTest, i) is (_, var name, Binding.RowSlotKind.Capability)
                ? new FieldAssignment([name], written[i], written[i].Location)
                : written[i]);
        foreach (var name in LeftOut(underTest, written.Count))
            arguments.Add(new FieldAssignment([name], new NoneExpr(at), at));
        return arguments;
    }

    internal static IEnumerable<string> CapabilitiesLeftOut(VerifyAssertion assertion, FunctionDecl underTest) =>
        Binding.ExpressionRootEnumerator.RootsOf(assertion)
            .SelectMany(root => WrittenCounts(root.Node, underTest))
            .SelectMany(written => LeftOut(underTest, written));

    private static IEnumerable<int> WrittenCounts(AstNode node, FunctionDecl underTest)
    {
        if (AppliedFunction(node, underTest) is not null)
            yield return node is CallExpr applied ? applied.Arguments.Count : 0;
        var children = node is CallExpr { Target: ItExpr } application ? application.Arguments : AstWalk.EvaluatedChildren(node);
        foreach (var child in children)
            foreach (var written in WrittenCounts(child, underTest))
                yield return written;
    }

    private static IEnumerable<string> LeftOut(FunctionDecl underTest, int written)
    {
        if (underTest.Kind != FunctionKind.Contextual)
            yield break;
        for (var i = written; HirTyping.PositionalRowSlot(underTest, i) is (_, var name, var kind); i++)
            if (kind == Binding.RowSlotKind.Capability)
                yield return name;
    }

    private static bool ExpectationContainsIt(VerifyExpectation e) =>
        (e.EqualityValue is not null && ContainsIt(e.EqualityValue))
        || (e.RejectsValue is not null && ContainsIt(e.RejectsValue))
        || (e.EmitsValues is not null && e.EmitsValues.Any(ContainsIt))
        || (e.PatternItems is not null && e.PatternItems.Any(p =>
            (p.Field is not null && ContainsIt(p.Field)) || (p.Predicate is not null && ContainsIt(p.Predicate))));

    private static bool ContainsIt(AstNode node) =>
        node is ItExpr || AstWalk.Children(node).Any(ContainsIt);

    private static AstNode Rewrite(AstNode node, Subject mk)
    {
        switch (node)
        {
            case CallExpr { Target: ItExpr } or ItExpr when AppliedFunction(node, mk.UnderTest) is not null:
            {
                var written = node is CallExpr applied
                    ? applied.Arguments.Select(a => Rewrite(a, mk)).ToList()
                    : new List<AstNode>();
                return new CallExpr(
                    mk.Make(node.Location),
                    mk.LabelsCapabilities ? WithCapabilities(written, mk.UnderTest, node.Location) : written,
                    node.Location)
                {
                    End = node.End,
                };
            }

            case CallExpr call:
                return call with
                {
                    Target = Rewrite(call.Target, mk),
                    Arguments = call.Arguments.Select(a => Rewrite(a, mk)).ToList(),
                };

            case BinaryExpr bin:
                return bin with { Left = Rewrite(bin.Left, mk), Right = Rewrite(bin.Right, mk) };

            case UnaryExpr un:
                return un with { Operand = Rewrite(un.Operand, mk) };

            case MemberAccessExpr ma:
                return ma with { Object = Rewrite(ma.Object, mk) };

            case IndexExpr idx:
                return idx with { Collection = Rewrite(idx.Collection, mk), Index = Rewrite(idx.Index, mk) };

            case ListExpr list:
                return list with { Elements = list.Elements.Select(e => Rewrite(e, mk)).ToList() };

            case IfExpr ife:
                return ife with
                {
                    Condition = Rewrite(ife.Condition, mk),
                    ThenBranch = Rewrite(ife.ThenBranch, mk),
                    ElseBranch = Rewrite(ife.ElseBranch, mk),
                };

            case SomeExpr some:
                return some with { Value = Rewrite(some.Value, mk) };

            case RoundedExpr rounded:
                return rounded with
                {
                    Operand = Rewrite(rounded.Operand, mk),
                    Increment = rounded.Increment is null ? null : Rewrite(rounded.Increment, mk),
                };

            case LambdaExpr lambda:
                return lambda with { Body = Rewrite(lambda.Body, mk) };

            case WithExpr with:
                return with with
                {
                    Base = Rewrite(with.Base, mk),
                    Assignments = with.Assignments.Select(a => Rewrite(a, mk)).ToList(),
                };

            case ConstructExpr construct:
                return construct with
                {
                    Assignments = construct.Assignments.Select(a => (FieldAssignment)Rewrite(a, mk)).ToList(),
                };

            case FieldAssignment fa:
                return fa with { Value = Rewrite(fa.Value, mk) };

            case IndexedFieldAssignment ifa:
                return ifa with
                {
                    Segments = ifa.Segments
                        .Select(s => s.Index is null ? s : s with { Index = Rewrite(s.Index, mk) }).ToList(),
                    Value = Rewrite(ifa.Value, mk),
                };

            case MatchExpr match:
                return match with
                {
                    Subject = Rewrite(match.Subject, mk),
                    Arms = match.Arms.Select(arm => arm with
                    {
                        Guard = arm.Guard is null ? null : Rewrite(arm.Guard, mk),
                        Body = Rewrite(arm.Body, mk),
                    }).ToList(),
                };

            case TableExpr table:
                return table with
                {
                    InputVars = table.InputVars.Select(v => Rewrite(v, mk)).ToList(),
                    Rows = table.Rows.Select(row => row with { Result = Rewrite(row.Result, mk) }).ToList(),
                };

            case Block block:
                return block with
                {
                    Statements = block.Statements.Select(s => Rewrite(s, mk)).ToList(),
                    TrailingExpr = block.TrailingExpr is null ? null : Rewrite(block.TrailingExpr, mk),
                };

            case ExprStatement exprStmt:
                return exprStmt with { Expression = Rewrite(exprStmt.Expression, mk) };

            case ReturnStatement ret:
                return ret with { Value = Rewrite(ret.Value, mk) };

            case LetStatement let:
                return let with { Value = Rewrite(let.Value, mk) };

            case IfStatement ifs:
                return ifs with
                {
                    Condition = Rewrite(ifs.Condition, mk),
                    ThenBlock = (Block)Rewrite(ifs.ThenBlock, mk),
                    ElseBlock = ifs.ElseBlock is null ? null : (Block)Rewrite(ifs.ElseBlock, mk),
                };

            case EmitStatement emit:
                return emit with { Event = Rewrite(emit.Event, mk) };

            case RejectStatement rej:
                return rej with { Error = Rewrite(rej.Error, mk) };

            // Leaves with no `it` to rewrite.
            default:
                return node;
        }
    }
}
