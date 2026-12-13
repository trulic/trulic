using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Hir;

/// <summary>What the typing decided at the construct a bound node was bound from, for a reader that walks bound nodes.
/// Each read keys on the node's written construct, so a node of another binding of the construct, or one
/// <see cref="UnboundHir"/> made, reads the same decision; a construct no binding reached, and a synthesized node
/// (<see cref="BoundNode.Synthesized"/>), reads none.</summary>
internal sealed partial class BoundModule
{
    /// <summary>The typed IR of the module that declares the construct <paramref name="node"/> was bound from.</summary>
    public BoundModule Owning(BoundNode node) => node.Synthesized ? this : Owning(node.Syntax);

    /// <summary>The module whose check <paramref name="node"/> is part of, when that is another module's.</summary>
    public ModuleDecl? ForeignCheckOwner(BoundNode node) => node.Synthesized ? null : Analysis.ForeignCheckOwner(node.Syntax);

    /// <summary>What the construct of <paramref name="node"/> resolves to.</summary>
    public BoundSymbol? SymbolAt(BoundNode node) => node.Synthesized ? null : SymbolOf(node.Syntax);

    /// <summary>The type the construct of <paramref name="node"/> has.</summary>
    public BoundType? TypeAt(BoundNode node) => node.Synthesized ? null : TypeOf(node.Syntax);

    /// <summary>As <see cref="ReadsPresentValue(AstNode)"/>, at the construct of <paramref name="node"/>.</summary>
    public bool ReadsPresentValue(BoundNode node) => !node.Synthesized && ReadsPresentValue(node.Syntax);

    /// <summary>As <see cref="ConversionAt(AstNode)"/>, at the construct of <paramref name="node"/>.</summary>
    public BoundConversionKind? ConversionAt(BoundNode node) => node.Synthesized ? null : ConversionAt(node.Syntax);

    /// <summary>The pattern this module binds for the construct of <paramref name="node"/>.</summary>
    public BoundPattern? PatternAt(BoundNode node) => node.Synthesized ? null : Pattern(node.Syntax);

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

    /// <summary>The rows of <paramref name="table"/> a value can reach, each with its written index.</summary>
    public IReadOnlyList<(BoundTableRow Row, int Index)> LiveRows(BoundTable table) =>
        table.Syntax is TableExpr written && !table.Synthesized
            ? [.. MatchArmSubsumption.LiveRows(written, Analysis).Select(row => (table.Rows[row.Index], row.Index))]
            : [.. table.Rows.Select((row, index) => (row, index))];

    private static IReadOnlyList<(BoundMatchArm Arm, int Index)> ArmsAt(
        BoundMatch match, IReadOnlyList<(MatchArm Arm, int Index)>? live) =>
        live is null
            ? [.. match.Arms.Select((arm, index) => (arm, index))]
            : [.. live.Select(arm => (match.Arms[arm.Index], arm.Index))];

    /// <summary>As <see cref="ClosedByUnguardedArms(MatchExpr, IReadOnlyCollection{string}?, CoverageDomain?)"/>, for a
    /// bound <c>match</c>.</summary>
    public bool ClosedByUnguardedArms(
        BoundMatch match, IReadOnlyCollection<string>? subjectVariants, CoverageDomain? subjectDomain = null) =>
        match.Syntax is MatchExpr written && ClosedByUnguardedArms(written, subjectVariants, subjectDomain);

    /// <summary>The roots of this module's values: each function body, check, transition and row, as the verification
    /// tiers walk them.</summary>
    public IEnumerable<CodeRoot> CodeRoots() => CodeRootEnumerator.Enumerate(Syntax, Analysis.BuiltOver);

    /// <summary>Each <c>match</c> of <paramref name="root"/>, with what the walk to it establishes.</summary>
    public IReadOnlyList<(BoundSite Site, BoundMatch Match)> MatchSitesIn(CodeRoot root) =>
        [.. SitesIn(root, static node => node is MatchExpr)
            .Select(site => (site, (BoundMatch)HirBinder.Unwrap(Bind(site.Node))))];

    /// <summary>The subject the guards of <paramref name="match"/> decide over at <paramref name="site"/>, when the
    /// subject is one name of a type whose values the guards can cover.</summary>
    public GuardCoverSubject? GuardCoverSubjectOf(BoundMatch match, BoundSite site) =>
        MatchArmSubsumption.GuardCoverSubjectOf((MatchExpr)match.Syntax, site, Analysis);

    /// <summary>As <see cref="GuardCoverOwns(MatchExpr, GuardCoverSubject)"/>, for a bound <c>match</c>.</summary>
    public bool GuardCoverOwns(BoundMatch match, GuardCoverSubject subject) =>
        GuardCoverOwns((MatchExpr)match.Syntax, subject);

    /// <summary>As <see cref="GuardCoverOtherNames(MatchExpr, GuardCoverSubject, BoundSite)"/>, for a bound
    /// <c>match</c>.</summary>
    public IReadOnlyList<string> GuardCoverOtherNames(BoundMatch match, GuardCoverSubject subject, BoundSite site) =>
        GuardCoverOtherNames((MatchExpr)match.Syntax, subject, site);

    /// <summary>Why the guards of <paramref name="match"/> at <paramref name="site"/> are not encoded, or null when they
    /// are.</summary>
    public string? GuardCoverContextDecline(BoundMatch match, GuardCoverSubject subject, BoundSite site, string contextName) =>
        MatchArmSubsumption.GuardCoverContextDecline((MatchExpr)match.Syntax, subject, site, contextName, Analysis);

    /// <summary>The function declaration this module, or the module that declares <paramref name="function"/>,
    /// binds for it.</summary>
    public BoundFunctionDecl FunctionOf(FunctionDecl function) =>
        Owning(function).NodeExactly(function) as BoundFunctionDecl
        ?? throw new InvalidOperationException(
            $"function `{function.Name}` is declared in no module that module `{Syntax.Name}` was analysed with, so it has no typed IR there");

    /// <summary>A pattern read as the value it is written as, such as a table cell <c>Status.Active</c>.</summary>
    public BoundExpr ValueOf(BoundPattern pattern) => Owning(pattern).Bind(pattern.Syntax);

    /// <summary>Each of <paramref name="checks"/> as typed IR, read through the typed IR of the module that declares
    /// it.</summary>
    public IReadOnlyList<BoundCheck> Checks(IEnumerable<CheckClause> checks) => [.. checks.Select(CheckOf)];

    /// <summary><paramref name="check"/> as typed IR, read through the typed IR of the module that declares it.</summary>
    public BoundCheck CheckOf(CheckClause check)
    {
        var owner = Owning(check.Condition);
        return owner.NodeExactly(check) as BoundCheck
            ?? new BoundCheck(check, check.Label, owner.Bind(check.Condition), owner.Bind(check.RejectsExpr), check.Because);
    }

    /// <summary>As <see cref="ClosedByUnguardedArms(BoundMatch, IReadOnlyCollection{string}?, CoverageDomain?)"/>, read off the arms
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

    /// <summary>As <see cref="Bind(AstNode)"/>, for a function: the one its declaring module binds, or, for one no
    /// binding reached, its parts read as <see cref="UnboundHir"/> reads them.</summary>
    public BoundFunctionDecl BindFunction(FunctionDecl function) =>
        Owning(function).NodeExactly(function) as BoundFunctionDecl ?? new UnboundHir(this).Function(function);

    /// <summary>As <see cref="BindFunction"/>, for a <c>forall</c> block.</summary>
    public BoundForall BindForall(ForallBlock block) =>
        Owning(block).NodeExactly(block) as BoundForall ?? new UnboundHir(this).Forall(block);

    /// <summary>As <see cref="BindFunction"/>, for a verify row.</summary>
    public BoundVerifyRow BindRow(VerifyAssertion row) =>
        Owning(row).NodeExactly(row) as BoundVerifyRow ?? new UnboundHir(this).Row(row);

    /// <summary>The type a <c>forall</c> binder ranges over, as <see cref="RangeOf(ForallBinding)"/> reads it.</summary>
    public ScopeType? RangeOf(BoundForallBinding binding) =>
        binding.Synthesized
            ? binding.Declared ?? (binding.Type is { } type ? ScopeType.Of(type) : null)
            : binding.Written.Type is { } written ? ScopeType.Of(written)
            : TypeOf(binding.Syntax) is { } used ? ScopeType.Of(used)
            : null;

    internal BoundExpr? SlottedExactly(AstNode syntax) =>
        _slotted.TryGetValue(syntax, out var wrapped) ? wrapped
        : _bySyntax.TryGetValue(syntax, out var node) ? node as BoundExpr
        : null;

    internal BoundNode? NodeExactly(AstNode syntax) => _bySyntax.TryGetValue(syntax, out var node) ? node : null;
}
