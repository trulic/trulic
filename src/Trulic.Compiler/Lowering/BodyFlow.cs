using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Lowering;

/// <summary>The control-flow shape a body lowers to: which nodes lower as values, and where a body
/// can fall off its end without a <c>return</c> or a <c>reject</c>.</summary>
internal static class BodyFlow
{
    public static bool CanEmit(AstNode node) => node switch
    {
        LiteralExpr or IdentifierExpr or QualifiedIdentifierExpr or BinaryExpr
            or UnaryExpr or CallExpr or MemberAccessExpr or IndexExpr or WithExpr
            or MatchExpr or TableExpr or ConstructExpr or SomeExpr or NoneExpr
            or IfExpr or ListExpr or RoundedExpr or FieldAssignment
            or LambdaExpr => true,
        ExprStatement es => CanEmit(es.Expression),
        _ => false,
    };

    public static bool CanEmit(BoundNode node) => node switch
    {
        BoundConversion conversion => CanEmit(conversion.Operand),
        BoundLanding landing => CanEmit(landing.Operand),
        BoundPresentRead read => CanEmit(read.Operand),
        BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } value } => CanEmit(value),
        BoundBlock or BoundErrorExpr or BoundIndexedFieldUpdate or BoundIt => false,
        BoundExpr => true,
        BoundExpressionStatement statement => CanEmit(statement.Expression),
        _ => false,
    };

    internal static AstNode? FallOff(
        AstNode body, Analysis.ModuleAnalysis? analysis,
        Func<MatchExpr, IReadOnlyList<(MatchArm Arm, int Index)>?>? keptArms = null,
        bool literalConditions = false) => body switch
    {
        ReturnStatement or RejectStatement => null,
        Block block => BlockFallOff(block, analysis, keptArms, literalConditions),
        IfStatement { Condition: LiteralExpr { Kind: LiteralKind.Boolean } literal } taken when literalConditions =>
            literal.RawValue is "true"
                ? FallOff(taken.ThenBlock, analysis, keptArms, literalConditions)
                : taken.ElseBlock is { } elseBlock ? FallOff(elseBlock, analysis, keptArms, literalConditions) : body,
        IfStatement { ElseBlock: { } elseBlock } closed =>
            FallOff(closed.ThenBlock, analysis, keptArms, literalConditions) ?? FallOff(elseBlock, analysis, keptArms, literalConditions),
        ExprStatement { Expression: MatchExpr match } => MatchFallOff(match, analysis, keptArms, literalConditions),
        MatchExpr match => MatchFallOff(match, analysis, keptArms, literalConditions),
        _ => body,
    };

    private static AstNode? BlockFallOff(
        Block block, Analysis.ModuleAnalysis? analysis, Func<MatchExpr, IReadOnlyList<(MatchArm Arm, int Index)>?>? keptArms,
        bool literalConditions)
    {
        AstNode? open = block;
        foreach (var statement in block.Statements)
            if ((open = FallOff(statement, analysis, keptArms, literalConditions)) is null)
                return null;
        return block.TrailingExpr switch
        {
            MatchExpr trailing when BlockReturnSemantics.IsStatementShaped(trailing) => FallOff(trailing, analysis, keptArms, literalConditions),
            not null => null,
            _ => open,
        };
    }

    private static AstNode? MatchFallOff(
        MatchExpr match, Analysis.ModuleAnalysis? analysis, Func<MatchExpr, IReadOnlyList<(MatchArm Arm, int Index)>?>? keptArms,
        bool literalConditions) =>
        (keptArms?.Invoke(match)
            ?? (analysis is null ? Analysis.MatchArmSubsumption.LiveArms(match) : Analysis.MatchArmSubsumption.LiveArms(match, analysis)))
            .Select(live => FallOff(live.Arm.Body, analysis, keptArms, literalConditions))
            .FirstOrDefault(point => point is not null);

    /// <summary>As <see cref="FallOff(AstNode, Analysis.ModuleAnalysis?, Func{MatchExpr, IReadOnlyList{ValueTuple{MatchArm, int}}?}?, bool)"/>,
    /// over the typed IR: the node a body can fall off at, or null when every path through it returns or rejects.
    /// <paramref name="hir"/> decides a <c>match</c>'s live arms; without it they are read off the arms alone.</summary>
    internal static BoundNode? FallOff(
        BoundNode body, BoundModule? hir,
        Func<BoundMatch, IReadOnlyList<(BoundMatchArm Arm, int Index)>?>? keptArms = null,
        bool literalConditions = false) => body switch
    {
        BoundReturn or BoundReject => null,
        BoundBlock { Form: BoundBlockForm.Block } block => BlockFallOff(block, hir, keptArms, literalConditions),
        BoundBlock { Form: BoundBlockForm.Statement, Statements: [var only] } => FallOff(only, hir, keptArms, literalConditions),
        BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } value } when HirBinder.Unwrap(value) is BoundMatch match =>
            MatchFallOff(match, hir, keptArms, literalConditions),
        BoundIf taken when literalConditions && HirBinder.Unwrap(taken.Condition) is BoundLiteral { Kind: LiteralKind.Boolean } literal =>
            literal.Value is "true"
                ? FallOff(taken.Then, hir, keptArms, literalConditions)
                : taken.Else is { } elseBlock ? FallOff(elseBlock, hir, keptArms, literalConditions) : body,
        BoundIf { Else: { } elseBlock } closed =>
            FallOff(closed.Then, hir, keptArms, literalConditions) ?? FallOff(elseBlock, hir, keptArms, literalConditions),
        BoundExpressionStatement { Expression: var value } when HirBinder.Unwrap(value) is BoundMatch match =>
            MatchFallOff(match, hir, keptArms, literalConditions),
        BoundExpr value when HirBinder.Unwrap(value) is BoundMatch match && !ReferenceEquals(match, value) =>
            FallOff(match, hir, keptArms, literalConditions),
        BoundMatch match => MatchFallOff(match, hir, keptArms, literalConditions),
        _ => body,
    };

    private static BoundNode? BlockFallOff(
        BoundBlock block, BoundModule? hir, Func<BoundMatch, IReadOnlyList<(BoundMatchArm Arm, int Index)>?>? keptArms,
        bool literalConditions)
    {
        BoundNode? open = block;
        foreach (var statement in block.Statements)
            if ((open = FallOff(statement, hir, keptArms, literalConditions)) is null)
                return null;
        return block.Result switch
        {
            { } trailing when HirBinder.Unwrap(trailing) is BoundMatch match && IsStatementShaped(match) =>
                FallOff(match, hir, keptArms, literalConditions),
            not null => null,
            _ => open,
        };
    }

    /// <summary>As <see cref="BlockReturnSemantics.IsStatementShaped"/>, for a <c>match</c> of the typed IR.</summary>
    internal static bool IsStatementShaped(BoundMatch match) =>
        match.Arms.Any(arm => arm.Body is BoundBlock { Form: BoundBlockForm.Block or BoundBlockForm.Statement }
            || arm.Body is BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } value }
                && HirBinder.Unwrap(value) is BoundMatch nested && IsStatementShaped(nested));

    private static BoundNode? MatchFallOff(
        BoundMatch match, BoundModule? hir, Func<BoundMatch, IReadOnlyList<(BoundMatchArm Arm, int Index)>?>? keptArms,
        bool literalConditions) =>
        (keptArms?.Invoke(match) ?? (hir is null ? BoundModule.LiveArmsUntyped(match) : hir.LiveArms(match)))
            .Select(live => FallOff(live.Arm.Body, hir, keptArms, literalConditions))
            .FirstOrDefault(point => point is not null);
}
