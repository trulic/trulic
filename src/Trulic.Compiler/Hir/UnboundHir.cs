using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Hir;

/// <summary>Reads a construct no binding reached, such as Ast the verification engine builds itself, as typed IR. A
/// construct <paramref name="known"/> binds reads as that module's node; every other construct is bound by its written
/// form alone, with no type and no symbol, the shape the binder gives a construct the typing says nothing about.</summary>
/// <remarks>A reader of the result takes every decision of the typing through <see cref="BoundModule"/>'s reads at a
/// node's construct, so a node made here reads what the typing decided at its construct, if anything.</remarks>
internal sealed class UnboundHir(BoundModule? known)
{
    public BoundExpr Expression(AstNode node) => known?.SlottedExactly(node) ?? Core(node);

    public BoundPattern Pattern(AstNode node) => known?.NodeExactly(node) as BoundPattern ?? PatternCore(node);

    public BoundStmt Statement(AstNode node) => known?.NodeExactly(node) as BoundStmt ?? StatementCore(node);

    public BoundBlock Block(Block block) => (BoundBlock)HirBinder.Unwrap(Expression(block));

    /// <summary>A position a case pattern destructures: <c>Field: pattern</c> or a positional pattern.</summary>
    public BoundNode PayloadItem(AstNode node) =>
        node is FieldAssignment named ? PatternField(named) : Pattern(node);

    /// <summary>A function no binding reached, such as one the verification engine builds for a transition claim, with
    /// each part the module binds read as that part.</summary>
    public BoundFunctionDecl Function(FunctionDecl function) =>
        known?.NodeExactly(function) as BoundFunctionDecl
        ?? new BoundFunctionDecl(
            function, function.Name, function.Visibility, function.Doc?.Text, function.Kind,
            [.. function.Params.Select(Parameter)], TypeRef(function.ReturnType), [],
            [.. function.RejectsChannels.Select(TypeRef)], [.. function.Capabilities],
            [.. function.Checks.Select(Check)], [.. function.VerifyBlocks.Select(Verify)], [.. function.ForallBlocks.Select(Forall)],
            function.Body is null ? null : (BoundBlock)HirBinder.Unwrap(Top(function.Body)), [.. function.Fulfills], function.Because);

    /// <summary>A value a declaration holds, such as a check's condition, read through the typed IR of the module that
    /// declares it, as a reader binds a value it is handed alone.</summary>
    private BoundExpr Top(AstNode node) => known is null ? Expression(node) : known.Owning(node).Bind(node);

    public BoundParameter Parameter(ParamDecl parameter) =>
        known?.NodeExactly(parameter) as BoundParameter
        ?? new BoundParameter(parameter, parameter.Name, TypeRef(parameter.Type), []);

    public BoundTypeRef TypeRef(TypeRef type) => known?.NodeExactly(type) as BoundTypeRef ?? new BoundTypeRef(type, null);

    public BoundCheck Check(CheckClause check) =>
        known?.NodeExactly(check) as BoundCheck
        ?? new BoundCheck(check, check.Label, Top(check.Condition), Top(check.RejectsExpr), check.Because);

    public BoundVerify Verify(VerifyBlock block) =>
        known?.NodeExactly(block) as BoundVerify
        ?? new BoundVerify(block, block.Name, [.. block.Assertions.Select(Row)], [.. block.Fulfills], block.Doc?.Text);

    public BoundForall Forall(ForallBlock block) =>
        known?.NodeExactly(block) as BoundForall
        ?? new BoundForall(
            block, block.Name,
            [.. block.Bindings.Select(binding => known?.NodeExactly(binding) as BoundForallBinding
                ?? new BoundForallBinding(binding, binding.Name, null, null, false))],
            block.Where is null ? null : Top(block.Where),
            [.. block.Assertions.Select(Row)], [.. block.Fulfills]);

    /// <summary>A row no binding reached: its inputs fill no slot the typing gave.</summary>
    public BoundVerifyRow Row(VerifyAssertion row) =>
        known?.NodeExactly(row) as BoundVerifyRow
        ?? new BoundVerifyRow(
            row, [.. row.Inputs.Select(input => new BoundRowInput(input, Top(input), null))], [],
            Expectation(row.Expected), row.SubjectExplicit, row.StartsFromState);

    private BoundExpectation Expectation(VerifyExpectation expected) =>
        known?.NodeExactly(expected) as BoundExpectation
        ?? new BoundExpectation(
            expected,
            expected.EqualityValue is null ? null : Top(expected.EqualityValue),
            expected.ComparisonOp,
            expected.PatternItems is null ? null : [.. expected.PatternItems.Select(item => new BoundExpectationItem(
                item,
                item.Field is null ? null : (BoundFieldInit)HirBinder.Unwrap(Top(item.Field)),
                item.Predicate is null ? null : Top(item.Predicate),
                item.BoundPath is null ? null : [.. item.BoundPath]))],
            expected.RejectsValue is null ? null : Top(expected.RejectsValue),
            expected.EmitsValues is null ? null : [.. expected.EmitsValues.Select(Top)],
            null,
            expected.NotTagged);

    private BoundRecordPatternField PatternField(FieldAssignment field) =>
        known?.NodeExactly(field) as BoundRecordPatternField
        ?? new BoundRecordPatternField(field, [.. field.Path], Pattern(field.Value));

    private BoundFieldInit FieldInit(FieldAssignment field) =>
        HirBinder.Unwrap(Expression(field)) as BoundFieldInit ?? (BoundFieldInit)Core(field);

    private BoundExpr Core(AstNode node)
    {
        switch (node)
        {
            case LiteralExpr literal:
                return new BoundLiteral(node, null, literal.Kind, literal.RawValue);
            case ItExpr:
                return new BoundIt(node, null, null);
            case IdentifierExpr id:
                return new BoundUnresolvedReference(node, null, id.Name);
            case QualifiedIdentifierExpr { Parts: ["self", var field] }:
                return new BoundFieldReference(node, null, field, new BoundFieldSymbol(field), WrittenWithSelf: true);
            case QualifiedIdentifierExpr path:
                return new BoundPath(node, null, [.. path.Parts], null, null);
            case MemberAccessExpr { Object: IdentifierExpr { Name: "self" } self } member:
                return new BoundFieldReference(node, null, member.MemberName, new BoundFieldSymbol(member.MemberName), WrittenWithSelf: true)
                {
                    SelfObject = Expression(self),
                };
            case MemberAccessExpr member:
                return new BoundMemberAccess(node, null, Expression(member.Object), member.MemberName, null);
            case BinaryExpr binary:
                return new BoundBinary(node, null, Expression(binary.Left), binary.Operator, Expression(binary.Right));
            case UnaryExpr unary:
                return new BoundUnary(node, null, unary.Operator, Expression(unary.Operand));
            case CallExpr call:
                return new BoundCall(node, null, Expression(call.Target), [.. call.Arguments.Select(Expression)], null, null, null);
            case IndexExpr index:
                return new BoundIndex(node, null, Expression(index.Collection), Expression(index.Index));
            case FieldAssignment field:
                return new BoundFieldInit(
                    node, null, [.. field.Path], field.Key is null ? null : Expression(field.Key), Expression(field.Value));
            case IndexedFieldAssignment indexed:
                return new BoundIndexedFieldUpdate(node, null,
                    [.. indexed.Segments.Select(segment => new BoundPathSegment(
                        segment, segment.FieldName, segment.Index is null ? null : Expression(segment.Index)))],
                    Expression(indexed.Value));
            case WithExpr with:
                return new BoundWith(node, null, Expression(with.Base), [.. with.Assignments.Select(Expression)]);
            case MatchExpr match:
                return new BoundMatch(
                    node, null, Expression(match.Subject),
                    [.. match.Arms.Select(arm => known?.NodeExactly(arm) as BoundMatchArm ?? new BoundMatchArm(
                        arm, Pattern(arm.Pattern), arm.Guard is null ? null : Expression(arm.Guard), Expression(arm.Body)))],
                    MatchArmSubsumption.DecisionOf(match, known?.Analysis));
            case TableExpr table:
                return new BoundTable(
                    node, null, [.. table.InputVars.Select(Expression)],
                    [.. table.Rows.Select(row => known?.NodeExactly(row) as BoundTableRow ?? new BoundTableRow(
                        row, [.. row.Patterns.Select(Pattern)], Expression(row.Result)))]);
            case ConstructExpr { Type.Name: "Map" } map when map.Assignments.All(assignment => assignment.IsMapEntry):
                return new BoundMap(node, null, TypeRef(map.Type), [.. map.Assignments.Select(FieldInit)]);
            case ConstructExpr construct:
                return new BoundRecord(
                    node, null, TypeRef(construct.Type), [.. construct.Assignments.Select(FieldInit)], construct.Bare);
            case SomeExpr some:
                return new BoundSome(node, null, Expression(some.Value));
            case NoneExpr:
                return new BoundNone(node, null);
            case IfExpr conditional:
                return new BoundConditional(
                    node, null, Expression(conditional.Condition), Expression(conditional.ThenBranch),
                    Expression(conditional.ElseBranch));
            case ListExpr list:
                return new BoundList(node, null, [.. list.Elements.Select(Expression)]);
            case LambdaExpr lambda:
                return new BoundLambda(node, null, lambda.Parameter, null, Expression(lambda.Body));
            case RoundedExpr rounded:
                return new BoundRounded(
                    node, null, Expression(rounded.Operand), rounded.RoundingMode, rounded.DecimalPlaces,
                    rounded.Increment is null ? null : Expression(rounded.Increment));
            case Block block:
                return new BoundBlock(
                    node, null, [.. block.Statements.Select(Statement)],
                    block.TrailingExpr is null ? null : Expression(block.TrailingExpr));
            case ExprStatement { Expression: var value }:
                return new BoundBlock(node, null, [], Expression(value));
            case LetStatement or ReturnStatement or RejectStatement or EmitStatement or IfStatement:
                return new BoundBlock(node, null, [Statement(node)], null);
            default:
                return new BoundErrorExpr(node, null, [.. AstWalk.Children(node).Select(Expression)]);
        }
    }

    private BoundPattern PatternCore(AstNode pattern) => pattern switch
    {
        IdentifierExpr { Name: "_" } => new BoundWildcardPattern(pattern, null, null),
        IdentifierExpr id when HirReader.IsValueName(id.Name) => new BoundBinderPattern(pattern, null, null, id.Name, null),
        IdentifierExpr id => new BoundVariantPattern(pattern, null, null, id.Name, null, null, []),
        QualifiedIdentifierExpr path => new BoundVariantPattern(pattern, null, null, path.Parts[^1], null, null, []),
        CallExpr call => new BoundVariantPattern(
            pattern, null, null, MatchArmSubsumption.VariantName(call) ?? HirBinder.CaseName(call.Target), null,
            Expression(call.Target), [.. call.Arguments.Select(Pattern)]),
        ConstructExpr construct => new BoundRecordPattern(
            pattern, null, null, construct.Bare ? null : TypeRef(construct.Type),
            [.. construct.Assignments.Select(PatternField)]),
        SomeExpr some => new BoundSomePattern(pattern, null, null, Pattern(some.Value)),
        NoneExpr => new BoundNonePattern(pattern, null, null),
        LiteralExpr or UnaryExpr { Operand: LiteralExpr } => new BoundLiteralPattern(pattern, null, null, Core(pattern)),
        BinaryExpr { Operator: ">" or ">=" or "<" or "<=" } comparison => new BoundComparisonPattern(
            pattern, null, null, Expression(comparison.Left), comparison.Operator, Expression(comparison.Right)),
        BindingPattern binding => new BoundAsPattern(
            pattern, null, null, Pattern(binding.Case),
            known?.NodeExactly(binding.Name) as BoundBinderPattern
            ?? new BoundBinderPattern(binding.Name, null, null, binding.Name.Name, null)),
        TypeCasePattern typeCase => new BoundTypeCasePattern(pattern, null, null, TypeRef(typeCase.Type)),
        _ => new BoundValuePattern(pattern, null, null, Core(pattern)),
    };

    private BoundStmt StatementCore(AstNode statement) => statement switch
    {
        LetStatement let => new BoundLet(
            let, let.Name, let.TypeAnnotation is null ? null : TypeRef(let.TypeAnnotation), Expression(let.Value), null),
        ReturnStatement @return => new BoundReturn(@return, Expression(@return.Value)),
        RejectStatement reject => new BoundReject(reject, Expression(reject.Error)),
        EmitStatement emit => new BoundEmit(emit, Expression(emit.Event)),
        IfStatement @if => new BoundIf(
            @if, Expression(@if.Condition), Block(@if.ThenBlock), @if.ElseBlock is null ? null : Block(@if.ElseBlock)),
        ExprStatement expression => new BoundExpressionStatement(expression, Expression(expression.Expression)),
        _ => new BoundExpressionStatement(statement, Expression(statement)),
    };
}
