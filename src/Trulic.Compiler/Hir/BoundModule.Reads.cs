using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Hir;

/// <summary>What the typing decided at the construct a bound node was bound from, for a reader that walks bound nodes.
/// Each read keys on the node's written construct, so a node of another binding of the construct, or one
/// <see cref="UnboundHir"/> made, reads the same decision; a construct no binding reached reads none.</summary>
internal sealed partial class BoundModule
{
    /// <summary>The typed IR of the module that declares the construct <paramref name="node"/> was bound from.</summary>
    public BoundModule Owning(BoundNode node) => Owning(node.Syntax);

    /// <summary>The module whose check <paramref name="node"/> is part of, when that is another module's.</summary>
    public ModuleDecl? ForeignCheckOwner(BoundNode node) => Analysis.ForeignCheckOwner(node.Syntax);

    /// <summary>What the construct of <paramref name="node"/> resolves to.</summary>
    public BoundSymbol? SymbolAt(BoundNode node) => SymbolOf(node.Syntax);

    /// <summary>The type the construct of <paramref name="node"/> has.</summary>
    public BoundType? TypeAt(BoundNode node) => TypeOf(node.Syntax);

    /// <summary>As <see cref="ReadsPresentValue(AstNode)"/>, at the construct of <paramref name="node"/>.</summary>
    public bool ReadsPresentValue(BoundNode node) => ReadsPresentValue(node.Syntax);

    /// <summary>As <see cref="ConversionAt(AstNode)"/>, at the construct of <paramref name="node"/>.</summary>
    public BoundConversionKind? ConversionAt(BoundNode node) => ConversionAt(node.Syntax);

    /// <summary>The pattern this module binds for the construct of <paramref name="node"/>.</summary>
    public BoundPattern? PatternAt(BoundNode node) => Pattern(node.Syntax);

    /// <summary>As <see cref="PathPrefixTypeOf(QualifiedIdentifierExpr, int)"/>, for a node written as a dotted name.</summary>
    public BoundType? PathPrefixTypeAt(BoundNode path, int parts) =>
        path.Syntax is QualifiedIdentifierExpr written ? PathPrefixTypeOf(written, parts) : null;

    /// <summary>As <see cref="SubjectReadByName(ItExpr)"/>, for a bound <c>it</c>.</summary>
    public string? SubjectReadByName(BoundIt subject) => subject.Syntax is ItExpr it ? SubjectReadByName(it) : null;

    /// <summary>As <see cref="HandlingOf(MatchExpr)"/>, for a bound <c>match</c>.</summary>
    public RejectionHandling? HandlingOf(BoundMatch match) => match.Syntax is MatchExpr written ? HandlingOf(written) : null;

    /// <summary>The arms of <paramref name="match"/> a value can reach, each with its written index.</summary>
    public IReadOnlyList<(BoundMatchArm Arm, int Index)> LiveArms(BoundMatch match) =>
        match.Syntax is MatchExpr written ? ArmsAt(match, LiveArms(written)) : ArmsAt(match, null);

    /// <summary>As <see cref="LiveArms(BoundMatch)"/>, read off the arms alone, with no analysis to type them.</summary>
    public static IReadOnlyList<(BoundMatchArm Arm, int Index)> LiveArmsUntyped(BoundMatch match) =>
        match.Syntax is MatchExpr written ? ArmsAt(match, MatchArmSubsumption.LiveArms(written)) : ArmsAt(match, null);

    private static IReadOnlyList<(BoundMatchArm Arm, int Index)> ArmsAt(
        BoundMatch match, IReadOnlyList<(MatchArm Arm, int Index)>? live) =>
        live is null
            ? [.. match.Arms.Select((arm, index) => (arm, index))]
            : [.. live.Select(arm => (match.Arms[arm.Index], arm.Index))];

    /// <summary>As <see cref="ClosedByUnguardedArms(MatchExpr, IReadOnlyCollection{string}?, CoverageDomain?)"/>, for a
    /// bound <c>match</c>.</summary>
    public bool ClosedByUnguardedArms(BoundMatch match, IReadOnlyCollection<string>? subjectVariants) =>
        match.Syntax is MatchExpr written && ClosedByUnguardedArms(written, subjectVariants);

    /// <summary>As <see cref="ClosedByUnguardedArms(BoundMatch, IReadOnlyCollection{string}?)"/>, read off the arms
    /// alone, with no analysis to type them.</summary>
    public static bool ClosedByUnguardedArmsUntyped(BoundMatch match, IReadOnlyCollection<string>? subjectVariants) =>
        match.Syntax is MatchExpr written
        && MatchArmSubsumption.ClosedByUnguardedArms(written, subjectVariants, subjectIsBoolean: false);

    /// <summary>The function a receiver call such as <c>n.Double()</c> names, with the arguments it passes in the
    /// function's parameter order, the receiver first, as <see cref="ReceiverFunctionCall(CallExpr)"/> reads them.</summary>
    public (BoundDeclarationSymbol Function, IReadOnlyList<BoundExpr> Arguments)? ReceiverFunctionCall(BoundCall call)
    {
        if (call.Syntax is not CallExpr written || ReceiverFunctionCall(written) is not var (function, arguments))
            return null;
        var unbound = new UnboundHir(this);
        return (function, [.. arguments.Select(unbound.Expression)]);
    }

    /// <summary>The value <paramref name="syntax"/> holds as typed IR: the node this module binds for it, or, for a
    /// construct no binding of this module reached, the node <see cref="UnboundHir"/> reads off its written form.</summary>
    public BoundExpr Bind(AstNode syntax) => new UnboundHir(this).Expression(syntax);

    /// <summary>As <see cref="Bind(AstNode)"/>, for a pattern.</summary>
    public BoundPattern BindPattern(AstNode syntax) => new UnboundHir(this).Pattern(syntax);

    /// <summary>As <see cref="Bind(AstNode)"/>, for a position a case pattern destructures: a pattern, or a
    /// <c>Field: pattern</c>.</summary>
    public BoundNode BindPayloadItem(AstNode syntax) => new UnboundHir(this).PayloadItem(syntax);

    internal BoundExpr? SlottedExactly(AstNode syntax) =>
        _slotted.TryGetValue(syntax, out var wrapped) ? wrapped
        : _bySyntax.TryGetValue(syntax, out var node) ? node as BoundExpr
        : null;

    internal BoundNode? NodeExactly(AstNode syntax) => _bySyntax.TryGetValue(syntax, out var node) ? node : null;
}
