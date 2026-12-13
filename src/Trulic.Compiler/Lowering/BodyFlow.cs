using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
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
}
