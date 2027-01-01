using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Trulic.Compiler.Syntax.Views;

/// <summary>Walks direct child views of an expression, statement, or pattern view. Mirrors
/// <c>AstWalk</c> on lossless CST views so semantic rules walk syntax without touching <c>Ast/</c>.</summary>
public static class SyntaxWalk
{
    public static IEnumerable<SyntaxView> EvaluatedChildren(SyntaxView view)
    {
        switch (view)
        {
            case MatchExpressionSyntax match:
                if (match.Subject is not null) yield return match.Subject;
                foreach (var arm in match.Arms)
                {
                    if (arm.Guard is not null) yield return arm.Guard;
                    if (arm.Body is not null) yield return arm.Body;
                }
                break;
            case TableExpressionSyntax table:
                foreach (var v in table.InputVars) yield return v;
                foreach (var row in table.Rows)
                    if (row.Result is not null) yield return row.Result;
                break;
            default:
                foreach (var child in Children(view)) yield return child;
                break;
        }
    }

    public static IEnumerable<(SyntaxView Child, bool Conditional)> ConditionalEdges(SyntaxView view)
    {
        switch (view)
        {
            case TernaryExpressionSyntax ife:
                if (ife.Condition is not null) yield return (ife.Condition, false);
                if (ife.ThenBranch is not null) yield return (ife.ThenBranch, true);
                if (ife.ElseBranch is not null) yield return (ife.ElseBranch, true);
                break;
            case MatchExpressionSyntax match:
                if (match.Subject is not null) yield return (match.Subject, false);
                foreach (var arm in match.Arms)
                {
                    if (arm.Guard is not null) yield return (arm.Guard, true);
                    if (arm.Body is not null) yield return (arm.Body, true);
                }
                break;
            case BinaryExpressionSyntax { Operator: "&&" or "||" } chain:
                if (chain.Left is not null) yield return (chain.Left, false);
                if (chain.Right is not null) yield return (chain.Right, true);
                break;
            case LambdaExpressionSyntax lambda:
                if (lambda.Body is not null) yield return (lambda.Body, true);
                break;
            case TableExpressionSyntax table:
                foreach (var input in table.InputVars) yield return (input, false);
                foreach (var row in table.Rows)
                    if (row.Result is not null) yield return (row.Result, true);
                break;
            default:
                foreach (var child in EvaluatedChildren(view))
                    yield return (child, false);
                break;
        }
    }

    public static IEnumerable<SyntaxView> PatternChildren(SyntaxView view)
    {
        switch (view)
        {
            case MatchExpressionSyntax match:
                foreach (var arm in match.Arms)
                    if (arm.Pattern is not null) yield return arm.Pattern;
                break;
            case TableExpressionSyntax table:
                foreach (var row in table.Rows)
                    foreach (var pattern in row.Patterns)
                        yield return pattern;
                break;
        }
    }

    /// <summary>The direct child views of <paramref name="view"/>, in written order. A view reads them once.</summary>
    public static ImmutableArray<SyntaxView> Children(SyntaxView view)
    {
        if (view.WalkedChildren is { } known) return ImmutableCollectionsMarshal.AsImmutableArray(known);
        var children = new List<SyntaxView>();
        AddChildren(view, children);
        return ImmutableCollectionsMarshal.AsImmutableArray(view.WalkedChildren = children.Count == 0 ? [] : [.. children]);
    }

    private static void AddChildren(SyntaxView view, List<SyntaxView> into)
    {
        switch (view)
        {
            case ParenthesizedExpressionSyntax paren:
                if (paren.Expression is not null) into.Add(paren.Expression);
                break;
            case ParenthesizedPatternSyntax parenPat:
                if (parenPat.Pattern is not null) into.Add(parenPat.Pattern);
                break;
            case BlockSyntax block:
                into.AddRange(block.Statements);
                break;
            case ExpressionStatementSyntax expr:
                if (expr.Expression is not null) into.Add(expr.Expression);
                break;
            case ReturnStatementSyntax ret:
                if (ret.Value is not null) into.Add(ret.Value);
                break;
            case LetStatementSyntax let:
                if (let.Value is not null) into.Add(let.Value);
                break;
            case IfStatementSyntax ifs:
                if (ifs.Condition is not null) into.Add(ifs.Condition);
                if (ifs.ThenBlock is not null) into.Add(ifs.ThenBlock);
                if (ifs.ElseBlock is not null) into.Add(ifs.ElseBlock);
                else if (ifs.ElseIf is not null) into.Add(ifs.ElseIf);
                break;
            case MemberAccessExpressionSyntax member:
                if (member.Object is not null) into.Add(member.Object);
                break;
            case MemberAccessPatternSyntax memberPat:
                if (memberPat.Object is not null) into.Add(memberPat.Object);
                break;
            case BinaryExpressionSyntax bin:
                if (bin.Left is not null) into.Add(bin.Left);
                if (bin.Right is not null) into.Add(bin.Right);
                break;
            case BinaryPatternSyntax binPat:
                if (binPat.Left is not null) into.Add(binPat.Left);
                if (binPat.Right is not null) into.Add(binPat.Right);
                break;
            case UnaryExpressionSyntax una:
                if (una.Operand is not null) into.Add(una.Operand);
                break;
            case UnaryPatternSyntax unaPat:
                if (unaPat.Operand is not null) into.Add(unaPat.Operand);
                break;
            case TernaryExpressionSyntax ife:
                if (ife.Condition is not null) into.Add(ife.Condition);
                if (ife.ThenBranch is not null) into.Add(ife.ThenBranch);
                if (ife.ElseBranch is not null) into.Add(ife.ElseBranch);
                break;
            case IndexExpressionSyntax idx:
                if (idx.Collection is not null) into.Add(idx.Collection);
                if (idx.Index is not null) into.Add(idx.Index);
                break;
            case SetExpressionSyntax set:
                into.AddRange(set.Elements);
                break;
            case ListExpressionSyntax list:
                into.AddRange(list.Elements);
                break;
            case ListPatternSyntax listPat:
                into.AddRange(listPat.Elements);
                break;
            case VerifyFactSequenceSyntax seq:
                into.AddRange(seq.Elements);
                break;
            case TableExpressionSyntax table:
                into.AddRange(table.InputVars);
                foreach (var row in table.Rows)
                {
                    into.AddRange(row.Patterns);
                    if (row.Result is not null) into.Add(row.Result);
                }
                break;
            case SomeExpressionSyntax some:
                if (some.Value is not null) into.Add(some.Value);
                break;
            case SomePatternSyntax somePat:
                if (somePat.Value is not null) into.Add(somePat.Value);
                break;
            case ComparisonPatternSyntax cmpPat:
                if (cmpPat.Right is not null) into.Add(cmpPat.Right);
                break;
            case BoundCasePatternSyntax binding:
                if (binding.Case is not null) into.Add(binding.Case);
                if (binding.Arguments is { } bArgs)
                    into.AddRange(bArgs);
                if (binding.Fields is { } bFields)
                    into.AddRange(bFields);
                break;
            case CasePayloadPatternSyntax payload:
                if (payload.Target is not null) into.Add(payload.Target);
                into.AddRange(payload.Arguments);
                break;
            case RecordPatternSyntax recPat:
                into.AddRange(recPat.Fields);
                break;
            case RoundedExpressionSyntax rounded:
                if (rounded.Operand is not null) into.Add(rounded.Operand);
                if (rounded.Increment is not null) into.Add(rounded.Increment);
                break;
            case WithExpressionSyntax with:
                if (with.Base is not null) into.Add(with.Base);
                into.AddRange(with.Assignments);
                break;
            case FieldAssignmentSyntax field:
                if (field.Key is not null) into.Add(field.Key);
                if (field.Value is not null) into.Add(field.Value);
                break;
            case IndexedFieldAssignmentSyntax indexed:
                foreach (var seg in indexed.Segments)
                    if (seg.Index is not null) into.Add(seg.Index);
                if (indexed.Value is not null) into.Add(indexed.Value);
                break;
            case CallExpressionSyntax call:
                if (call.Target is not null) into.Add(call.Target);
                into.AddRange(call.Arguments);
                break;
            case ConstructExpressionSyntax ctor:
                into.AddRange(ctor.Assignments);
                break;
            case EmitStatementSyntax emit:
                if (emit.Event is not null) into.Add(emit.Event);
                break;
            case RejectStatementSyntax rej:
                if (rej.Error is not null) into.Add(rej.Error);
                break;
            case MatchExpressionSyntax match:
                if (match.Subject is not null) into.Add(match.Subject);
                foreach (var arm in match.Arms)
                {
                    if (arm.Pattern is not null) into.Add(arm.Pattern);
                    if (arm.Guard is not null) into.Add(arm.Guard);
                    if (arm.Body is not null) into.Add(arm.Body);
                }
                break;
            case LambdaExpressionSyntax lambda:
                if (lambda.Body is not null) into.Add(lambda.Body);
                break;
            case FieldExpectationSyntax fieldExp:
                if (fieldExp.Value is not null) into.Add(fieldExp.Value);
                if (fieldExp.Predicate is not null) into.Add(fieldExp.Predicate);
                break;
            case FieldComparisonExpectationSyntax cmpExp:
                if (cmpExp.Right is not null) into.Add(cmpExp.Right);
                break;
            case NestedFieldExpectationSyntax nestedExp:
                into.AddRange(nestedExp.Items);
                break;
        }
    }

    /// <summary>Every written expression, statement, or block root of <paramref name="module"/>:
    /// function bodies, checks, transition arrows and clauses, examples, tag arguments, and verify/forall rows.</summary>
    public static IEnumerable<SyntaxView> WrittenRoots(ModuleSyntax module)
    {
        foreach (var decl in module.Declarations)
        {
            foreach (var (tag, _) in DeclarationTags(decl))
                foreach (var argument in tag.Args)
                    if (argument.Value is { } value)
                        yield return value;
            switch (decl)
            {
                case FunctionDeclarationSyntax fn:
                    if (fn.Body is not null) yield return fn.Body;
                    foreach (var check in fn.Checks)
                    {
                        if (check.Condition is not null) yield return check.Condition;
                        if (check.RejectsExpr is not null) yield return check.RejectsExpr;
                    }
                    foreach (var block in fn.VerifyBlocks)
                        foreach (var row in block.Assertions)
                            foreach (var root in VerifyRowRoots(row))
                                yield return root;
                    foreach (var block in fn.ForallBlocks)
                    {
                        if (block.Where is not null) yield return block.Where;
                        foreach (var row in block.Assertions)
                            foreach (var root in VerifyRowRoots(row))
                                yield return root;
                    }
                    break;

                case TypeAliasDeclarationSyntax alias:
                    foreach (var check in alias.Checks)
                    {
                        if (check.Condition is not null) yield return check.Condition;
                        if (check.RejectsExpr is not null) yield return check.RejectsExpr;
                    }
                    foreach (var block in alias.VerifyBlocks)
                        foreach (var row in block.Assertions)
                            foreach (var root in VerifyRowRoots(row))
                                yield return root;
                    break;

                case RecordDeclarationSyntax record:
                    foreach (var check in record.Checks)
                    {
                        if (check.Condition is not null) yield return check.Condition;
                        if (check.RejectsExpr is not null) yield return check.RejectsExpr;
                    }
                    if (record.Transitions is { } recordTransitions)
                        foreach (var root in TransitionRoots(recordTransitions))
                            yield return root;
                    foreach (var example in record.Examples)
                        foreach (var assignment in example.Assignments)
                            if (assignment.Value is not null) yield return assignment.Value;
                    break;

                case UnionDeclarationSyntax { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionRoots(unionTransitions))
                        yield return root;
                    break;

                case ConstDeclarationSyntax { Value: { } value }:
                    yield return value;
                    break;
            }
        }
    }

    private static IEnumerable<SyntaxView> TransitionRoots(TransitionsBlockSyntax transitions)
    {
        if (transitions.InitRecord is { } initRecord)
            foreach (var assignment in initRecord)
                if (assignment.Value is not null) yield return assignment.Value;

        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
                foreach (var root in ArrowRoots(arrow))
                    yield return root;
            if (entry.Clauses is { } clauses)
                foreach (var root in ArrowRoots(clauses))
                    yield return root;
            if (entry.OtherwiseRejects is not null)
                yield return entry.OtherwiseRejects;
        }

        foreach (var group in transitions.Handles)
            foreach (var fact in group.Facts)
                foreach (var arrow in fact.Arrows)
                    foreach (var root in ArrowRoots(arrow))
                        yield return root;

        foreach (var block in transitions.VerifyBlocks)
            foreach (var row in block.Assertions)
                foreach (var root in VerifyRowRoots(row))
                    yield return root;

        foreach (var block in transitions.ForallBlocks)
        {
            if (block.Where is not null) yield return block.Where;
            foreach (var row in block.Assertions)
                foreach (var root in VerifyRowRoots(row))
                    yield return root;
        }
    }

    private static IEnumerable<SyntaxView> ArrowRoots(TransitionArrowSyntax arrow)
    {
        if (arrow.Guard is not null) yield return arrow.Guard;
        if (arrow.TargetVariant is not null) yield return arrow.TargetVariant;
        foreach (var check in arrow.Checks)
        {
            if (check.Condition is not null) yield return check.Condition;
            if (check.RejectsExpr is not null) yield return check.RejectsExpr;
        }
        foreach (var value in arrow.Events) yield return value;
        foreach (var update in arrow.WithUpdates)
            if (update.Value is not null) yield return update.Value;
    }

    private static IEnumerable<SyntaxView> VerifyRowRoots(VerifyRowSyntax row)
    {
        foreach (var input in row.Inputs)
            yield return input;
        if (row.Expected is not { } expected)
            yield break;
        if (expected.EqualityValue is not null) yield return expected.EqualityValue;
        if (expected.Law is not null) yield return expected.Law;
        if (expected.RejectsValue is not null) yield return expected.RejectsValue;
        if (expected.EmitsValues is { } emits)
            foreach (var emitted in emits)
                yield return emitted;
        if (expected.PatternItems is { } items)
            foreach (var item in items)
                yield return item;
    }

    internal static IEnumerable<(TagApplicationSyntax Tag, bool Attribute)> DeclarationTags(
        DeclarationSyntax declaration, bool skipTransitions = false)
    {
        if (declaration is FunctionDeclarationSyntax function)
        {
            foreach (var tag in function.Tags)
                yield return (tag, false);
            foreach (var parameter in function.Params)
                foreach (var tag in parameter.Tags)
                    yield return (tag, true);
            foreach (var tag in function.ReturnTags)
                yield return (tag, false);
            yield break;
        }
        if (declaration is RecordDeclarationSyntax or ConstDeclarationSyntax)
            foreach (var tag in declaration.Tags)
                yield return (tag, false);

        var fields = declaration switch
        {
            RecordDeclarationSyntax record => record.Fields,
            TraitDeclarationSyntax trait => trait.Fields,
            TagDeclarationSyntax tag => tag.Fields,
            _ => [],
        };
        foreach (var field in fields)
            foreach (var tag in field.Tags)
                yield return (tag, declaration is RecordDeclarationSyntax);

        var variants = declaration switch
        {
            UnionDeclarationSyntax union => union.Variants,
            ErrorDeclarationSyntax error => error.Variants,
            _ => [],
        };
        foreach (var variant in variants)
            foreach (var field in variant.Fields)
                foreach (var tag in field.Tags)
                    yield return (tag, false);

        var transitions = declaration switch
        {
            RecordDeclarationSyntax record when !skipTransitions => record.Transitions,
            UnionDeclarationSyntax union => union.Transitions,
            _ => null,
        };
        if (transitions is null) yield break;
        foreach (var entry in transitions.Entries)
            foreach (var parameter in entry.Params)
                foreach (var tag in parameter.Tags)
                    yield return (tag, true);
    }

}
