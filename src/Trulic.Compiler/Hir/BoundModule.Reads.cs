using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

/// <summary>What the typing decided at the construct a bound node was bound from, for a reader that walks bound nodes.
/// Each read keys on the node's written construct; a construct no binding reached, and a synthesized node
/// (<see cref="BoundNode.Synthesized"/>), reads none.</summary>
internal sealed partial class BoundModule
{
    /// <summary>The typed IR of the module that declares the construct <paramref name="node"/> was bound from.</summary>
    public BoundModule Owning(BoundNode node) => node.Synthesized ? this : Owning(node.Syntax);

    /// <summary>The module whose check <paramref name="node"/> is part of, when that is another module's.</summary>
    public ParsedModule? ForeignCheckOwner(BoundNode node) => node.Synthesized ? null : Analysis.ForeignCheckOwner(node.Syntax);

    /// <summary>What the construct of <paramref name="node"/> resolves to.</summary>
    public BoundSymbol? SymbolAt(BoundNode node) => node.Synthesized ? null : SymbolOf(node.Syntax);

    /// <summary>The type the construct of <paramref name="node"/> has.</summary>
    public BoundType? TypeAt(BoundNode node) => node.Synthesized ? null : TypeOf(node.Syntax);

    /// <summary>As <see cref="ReadsPresentValue(SyntaxNode)"/>, at the construct of <paramref name="node"/>.</summary>
    public bool ReadsPresentValue(BoundNode node) => !node.Synthesized && ReadsPresentValue(node.Syntax);

    /// <summary>As <see cref="ConversionAt(SyntaxNode)"/>, at the construct of <paramref name="node"/>.</summary>
    public BoundConversionKind? ConversionAt(BoundNode node) => node.Synthesized ? null : ConversionAt(node.Syntax);

    /// <summary>The pattern this module binds for the construct of <paramref name="node"/>.</summary>
    public BoundPattern? PatternAt(BoundNode node) => node.Synthesized ? null : Pattern(node.Syntax);

    /// <summary>As <see cref="PathPrefixTypeOf(QualifiedNameExpressionSyntax, int)"/>, for a node written as a dotted name.</summary>
    public BoundType? PathPrefixTypeAt(BoundNode path, int parts) =>
        !path.Synthesized && SyntaxView.Of(path.Syntax) is QualifiedNameExpressionSyntax written
            ? PathPrefixTypeOf(written, parts)
            : null;

    /// <summary>As <see cref="SubjectReadByName(ItExpressionSyntax)"/>, for a bound <c>it</c>.</summary>
    public string? SubjectReadByName(BoundIt subject) =>
        !subject.Synthesized && SyntaxView.Of(subject.Syntax) is ItExpressionSyntax it
            ? SubjectReadByName(it)
            : null;

    /// <summary>As <see cref="HandlingOf(MatchExpressionSyntax)"/>, for a bound <c>match</c>.</summary>
    public RejectionHandling? HandlingOf(BoundMatch match) =>
        !match.Synthesized && SyntaxView.Of(match.Syntax) is MatchExpressionSyntax written
            ? HandlingOf(written)
            : null;

    /// <summary>The arms of <paramref name="match"/> a value can reach, each with its written index.</summary>
    public IReadOnlyList<(BoundMatchArm Arm, int Index)> LiveArms(BoundMatch match) =>
        !match.Synthesized && SyntaxView.Of(match.Syntax) is MatchExpressionSyntax written
            ? ArmsAt(match, LiveArms(written))
            : ArmsAt(match, null);

    /// <summary>As <see cref="LiveArms(BoundMatch)"/>, read off the arms alone, with no analysis to type them.</summary>
    public static IReadOnlyList<(BoundMatchArm Arm, int Index)> LiveArmsUntyped(BoundMatch match) =>
        !match.Synthesized && SyntaxView.Of(match.Syntax) is MatchExpressionSyntax written
            ? ArmsAt(match, MatchArmSubsumption.LiveArms(written))
            : ArmsAt(match, null);

    /// <summary>The rows of <paramref name="table"/> a value can reach, each with its written index.</summary>
    public IReadOnlyList<(BoundTableRow Row, int Index)> LiveRows(BoundTable table) =>
        !table.Synthesized && SyntaxView.Of(table.Syntax) is TableExpressionSyntax written
            ? [.. MatchArmSubsumption.LiveRows(written, Analysis).Select(row => (table.Rows[row.Index], row.Index))]
            : [.. table.Rows.Select((row, index) => (row, index))];

    /// <summary>As <see cref="LiveRows(BoundTable)"/>, read off the rows alone, with no analysis to type them.</summary>
    public static IReadOnlyList<(BoundTableRow Row, int Index)> LiveRowsUntyped(BoundTable table) =>
        !table.Synthesized && SyntaxView.Of(table.Syntax) is TableExpressionSyntax written
            ? [.. MatchArmSubsumption.LiveRows(written, analysis: null).Select(row => (table.Rows[row.Index], row.Index))]
            : [.. table.Rows.Select((row, index) => (row, index))];

    /// <summary>Whether the rows of <paramref name="table"/> take every value of its inputs, a union input by its
    /// cases (<see cref="MatchArmSubsumption.CoversResolvedInputs"/>).</summary>
    public bool ClosedByRows(BoundTable table) => ClosedByRows(table, Analysis);

    /// <summary>As <see cref="ClosedByRows(BoundTable)"/>, read off the rows alone, with no analysis to type them.</summary>
    public static bool ClosedByRowsUntyped(BoundTable table) => ClosedByRows(table, analysis: null);

    /// <summary>Remove dead arms in source order only while the remaining patterns still close the input
    /// domain that the proof encoder reads. A later arm can become necessary after an earlier removal.</summary>
    public MatchArmSubsumption.ReadOnlyIndexSet RemovableRows(BoundExpr decision, IEnumerable<int> deadRows)
    {
        var removable = new HashSet<int>();
        var without = new MatchArmSubsumption.ReadOnlyIndexSet(removable);
        var closed = ClosedWithout(decision, without);
        foreach (var row in deadRows.OrderBy(row => row))
        {
            removable.Add(row);
            if (closed && !ClosedWithout(decision, without)) removable.Remove(row);
        }
        return without;
    }

    private bool ClosedWithout(BoundExpr decision, MatchArmSubsumption.ReadOnlyIndexSet without) => decision switch
    {
        BoundTable { View: TableExpressionSyntax table } =>
            MatchArmSubsumption.CoversResolvedInputs(table, Analysis, without),
        BoundTable table => table.Rows.Where((_, index) => !without.Contains(index))
            .Any(row => row.Patterns.All(pattern => pattern is BoundWildcardPattern)),
        BoundMatch { Handled: null, View: MatchExpressionSyntax syntax } match when match.Arms.All(a => a.Guard is null) =>
            MatchArmSubsumption.ClosedByUnguardedArms(syntax, null, false,
                subjectDomain: match.Decision.Coverage, analysis: Analysis, without: without),
        _ => false,
    };

    private static bool ClosedByRows(BoundTable table, ModuleAnalysis? analysis) =>
        !table.Synthesized && SyntaxView.Of(table.Syntax) is TableExpressionSyntax written
            ? analysis is null
                ? MatchArmSubsumption.ClosingRowIndex(written, analysis: null) >= 0
                : MatchArmSubsumption.CoversResolvedInputs(written, analysis)
            : table.Rows.Any(row => row.Patterns.All(pattern => pattern is BoundWildcardPattern));

    private static IReadOnlyList<(BoundMatchArm Arm, int Index)> ArmsAt(
        BoundMatch match, IReadOnlyList<(MatchArmSyntax Arm, int Index)>? live) =>
        live is null
            ? [.. match.Arms.Select((arm, index) => (arm, index))]
            : [.. live.Select(arm => (match.Arms[arm.Index], arm.Index))];

    /// <summary>As <see cref="ClosedByUnguardedArms(MatchExpressionSyntax, IReadOnlyCollection{string}?, CoverageDomain?)"/>,
    /// for a bound <c>match</c>.</summary>
    public bool ClosedByUnguardedArms(
        BoundMatch match, IReadOnlyCollection<string>? subjectVariants, CoverageDomain? subjectDomain = null) =>
        !match.Synthesized && SyntaxView.Of(match.Syntax) is MatchExpressionSyntax written
        && ClosedByUnguardedArms(written, subjectVariants, subjectDomain);

    /// <summary>The roots of this module's values: each function body, check, transition and row, as the verification
    /// tiers walk them.</summary>
    public IEnumerable<CodeRoot> CodeRoots() => CodeRootEnumerator.Enumerate(Syntax, Analysis.BuiltOver);

    /// <summary>Each <c>match</c> of <paramref name="root"/>, with what the walk to it establishes.</summary>
    public IReadOnlyList<(BoundSite Site, BoundMatch Match)> MatchSitesIn(CodeRoot root) =>
        [.. SitesIn(root, static node => node is MatchExpressionSyntax)
            .Select(site => (site, (BoundMatch)HirBinder.Unwrap(Bind(site.Node))))];

    /// <summary>The subject the guards of <paramref name="match"/> decide over at <paramref name="site"/>, when the
    /// subject is one name of a type whose values the guards can cover.</summary>
    public GuardCoverSubject? GuardCoverSubjectOf(BoundMatch match, BoundSite site) =>
        MatchArmSubsumption.GuardCoverSubjectOf((MatchExpressionSyntax)SyntaxView.Of(match.Syntax)!, site, Analysis);

    /// <summary>As <see cref="GuardCoverOwns(MatchExpressionSyntax, GuardCoverSubject)"/>, for a bound <c>match</c>.</summary>
    public bool GuardCoverOwns(BoundMatch match, GuardCoverSubject subject) =>
        GuardCoverOwns((MatchExpressionSyntax)SyntaxView.Of(match.Syntax)!, subject);

    /// <summary>As <see cref="GuardCoverOtherNames(MatchExpressionSyntax, GuardCoverSubject, BoundSite)"/>, for a bound
    /// <c>match</c>.</summary>
    public IReadOnlyList<string> GuardCoverOtherNames(BoundMatch match, GuardCoverSubject subject, BoundSite site) =>
        GuardCoverOtherNames((MatchExpressionSyntax)SyntaxView.Of(match.Syntax)!, subject, site);

    /// <summary>Why the guards of <paramref name="match"/> at <paramref name="site"/> are not encoded, or null when they
    /// are.</summary>
    public string? GuardCoverContextDecline(BoundMatch match, GuardCoverSubject subject, BoundSite site, string contextName) =>
        MatchArmSubsumption.GuardCoverContextDecline((MatchExpressionSyntax)SyntaxView.Of(match.Syntax)!, subject, site, contextName, Analysis);

    /// <summary>The function declaration this module, or the module that declares <paramref name="function"/>,
    /// binds for it.</summary>
    public BoundFunctionDecl FunctionOf(FunctionDeclarationSyntax function) =>
        Owning(function).NodeExactly(function) as BoundFunctionDecl
        ?? throw new InvalidOperationException(
            $"function `{function.Name}` is declared in no module that module `{Syntax.Name}` was analysed with, so it has no typed IR there");

    /// <summary>A pattern read as the value it is written as, such as a table cell <c>Status.Active</c>.</summary>
    public BoundExpr ValueOf(BoundPattern pattern) => pattern switch
    {
        BoundLiteralPattern literal => literal.Value,
        BoundValuePattern value => value.Value,
        BoundWildcardPattern => new BoundUnresolvedReference(pattern.Syntax, pattern.Type, "_"),
        BoundBinderPattern binder => new BoundBinderReference(pattern.Syntax, pattern.Type, binder.Name, binder.Symbol),
        BoundEnumPattern member => member.WrittenPath is { Count: > 1 } parts
            ? new BoundPath(pattern.Syntax, pattern.Type, [.. parts], null, member.Symbol)
            : new BoundEnumMemberReference(pattern.Syntax, pattern.Type, member.Member, member.Symbol),
        BoundVariantPattern variant when variant.Payload.Length > 0 => new BoundCall(
            pattern.Syntax,
            pattern.Type,
            variant.Head
                ?? (variant.WrittenPath is { Count: > 1 } headParts
                    ? new BoundPath(pattern.Syntax, pattern.Type, [.. headParts], null, variant.Symbol)
                    : new BoundVariantReference(pattern.Syntax, pattern.Type, variant.Variant, variant.Symbol)),
            [.. variant.Payload.Select(ValueOf)],
            variant.Symbol,
            null,
            null),
        BoundVariantPattern variant => variant.WrittenPath is { Count: > 1 } parts
            ? new BoundPath(pattern.Syntax, pattern.Type, [.. parts], null, variant.Symbol)
            : new BoundVariantReference(pattern.Syntax, pattern.Type, variant.Variant, variant.Symbol),
        BoundSomePattern some => new BoundSome(pattern.Syntax, pattern.Type, ValueOf(some.Value)),
        BoundNonePattern => new BoundNone(pattern.Syntax, pattern.Type),
        BoundComparisonPattern comparison => new BoundBinary(pattern.Syntax, pattern.Type, comparison.Subject, comparison.Operator, comparison.Operand),
        BoundAsPattern @as => ValueOf(@as.Inner),
        BoundRecordPattern record => new BoundRecord(
            pattern.Syntax,
            pattern.Type,
            record.Head ?? new BoundTypeRef(Synthesis.NoSyntax, record.Type) { Synthesized = true, SynthesizedAt = pattern.Location },
            [.. record.Fields.Select(field => new BoundFieldInit(field.Syntax, field.Pattern.Type, field.Path, null, ValueOf(field.Pattern)))],
            record.Head is null),
        BoundTypeCasePattern typeCase => new BoundTypeNameReference(pattern.Syntax, pattern.Type, typeCase.CaseType.Head, null),
        _ => Owning(pattern).SlottedExactly(pattern.Syntax) ?? new BoundErrorExpr(pattern.Syntax, pattern.Type, []),
    };

    /// <summary>Each of <paramref name="checks"/> as typed IR, read through the typed IR of the module that declares
    /// it.</summary>
    public IReadOnlyList<BoundCheck> Checks(IEnumerable<CheckClauseSyntax> checks) => [.. checks.Select(CheckOf)];

    /// <summary><paramref name="check"/> as typed IR, read through the typed IR of the module that declares it.</summary>
    public BoundCheck CheckOf(CheckClauseSyntax check)
    {
        var owner = check.Condition is { } condition ? Owning(condition) : Owning(check);
        return owner.NodeExactly(check) as BoundCheck
            ?? new BoundCheck(
                check.Node,
                check.Label,
                check.Condition is { } cond
                    ? owner.Bind(cond)
                    : new BoundErrorExpr(Synthesis.NoSyntax, null, []) { Synthesized = true, SynthesizedAt = check.Location },
                check.RejectsExpr is { } rej
                    ? owner.Bind(rej)
                    : new BoundErrorExpr(Synthesis.NoSyntax, null, []) { Synthesized = true, SynthesizedAt = check.Location },
                check.Because);
    }

    /// <summary>As <see cref="ClosedByUnguardedArms(BoundMatch, IReadOnlyCollection{string}?, CoverageDomain?)"/>, read off the arms
    /// alone, with no analysis to type them.</summary>
    public static bool ClosedByUnguardedArmsUntyped(BoundMatch match, IReadOnlyCollection<string>? subjectVariants) =>
        !match.Synthesized && SyntaxView.Of(match.Syntax) is MatchExpressionSyntax written
        && MatchArmSubsumption.ClosedByUnguardedArms(written, subjectVariants, subjectIsBoolean: false);

    /// <summary>The function a receiver call such as <c>n.Double()</c> names, with the arguments it passes in the
    /// function's parameter order, the receiver first, as <see cref="ReceiverFunctionCall(CallExpressionSyntax)"/> reads them.</summary>
    public static (BoundDeclarationSymbol Function, IReadOnlyList<BoundExpr> Arguments)? ReceiverFunctionCall(BoundCall call) =>
        call is { Receiver: { } receiver, Target: BoundDeclarationSymbol function }
            ? (function, [receiver, .. call.Arguments])
            : null;

    /// <summary>The value <paramref name="syntax"/> holds as typed IR in its declaring module.</summary>
    public BoundExpr Bind(SyntaxNode syntax)
    {
        var unwrapped = UnwrapParentheses(syntax);
        var owner = Owning(unwrapped);
        if (owner.SlottedExactly(unwrapped) is { } slotted)
            return slotted;
        if (owner.NodeExactly(unwrapped) is BoundPattern pattern)
            return ValueOf(pattern);
        return new BoundErrorExpr(unwrapped, null, []);
    }

    /// <summary>As <see cref="Bind(SyntaxNode)"/>, for a syntax view.</summary>
    public BoundExpr Bind(SyntaxView syntax) => Bind(syntax.Node);

    /// <summary>As <see cref="Bind(SyntaxNode)"/>, for a pattern.</summary>
    public BoundPattern BindPattern(SyntaxNode syntax) =>
        Owning(syntax).NodeExactly(syntax) as BoundPattern
        ?? throw new InvalidOperationException($"no binding reached pattern `{syntax.Kind}` at {syntax.Location}");

    /// <summary>As <see cref="BindPattern(SyntaxNode)"/>, for a syntax view.</summary>
    public BoundPattern BindPattern(SyntaxView syntax) => BindPattern(syntax.Node);

    /// <summary>As <see cref="Bind(SyntaxNode)"/>, for a position a case pattern destructures: a pattern, or a
    /// <c>Field: pattern</c>.</summary>
    public BoundNode BindPayloadItem(SyntaxNode syntax) =>
        Owning(syntax).NodeExactly(syntax)
        ?? throw new InvalidOperationException($"no binding reached payload item `{syntax.Kind}` at {syntax.Location}");

    /// <summary>As <see cref="BindPayloadItem(SyntaxNode)"/>, for a syntax view.</summary>
    public BoundNode BindPayloadItem(SyntaxView syntax) => BindPayloadItem(syntax.Node);

    /// <summary>The function declaration <paramref name="function"/> as bound by its declaring module.</summary>
    public BoundFunctionDecl BindFunction(FunctionDeclarationSyntax function) => FunctionOf(function);

    /// <summary>As <see cref="BindFunction"/>, for a <c>forall</c> block.</summary>
    public BoundForall BindForall(ForallBlockSyntax block) =>
        Owning(block).NodeExactly(block) as BoundForall
        ?? throw new InvalidOperationException($"no binding reached forall block `{block.Name}` at {block.Location}");

    /// <summary>As <see cref="BindFunction"/>, for a verify row.</summary>
    public BoundVerifyRow BindRow(VerifyRowSyntax row) =>
        Owning(row).NodeExactly(row) as BoundVerifyRow
        ?? throw new InvalidOperationException($"no binding reached verify row at {row.Location}");

    /// <summary>The type a <c>forall</c> binder ranges over, as <see cref="RangeOf(ForallBindingSyntax)"/> reads it.</summary>
    public ScopeType? RangeOf(BoundForallBinding binding) =>
        binding.Synthesized
            ? binding.Declared ?? (binding.Type is { } type ? ScopeType.Of(type) : null)
            : binding.WrittenSyntax?.Type is { } written ? ScopeType.Of(written)
            : TypeOf(binding.Syntax) is { } used ? ScopeType.Of(used)
            : null;

    internal BoundExpr? SlottedExactly(SyntaxNode syntax) =>
        _slotted.TryGetValue(syntax, out var wrapped) ? wrapped
        : _bySyntax.TryGetValue(syntax, out var node) ? node as BoundExpr
        : null;

    internal BoundExpr? SlottedExactly(SyntaxView syntax) => SlottedExactly(syntax.Node);

    internal BoundNode? NodeExactly(SyntaxNode syntax) => _bySyntax.TryGetValue(syntax, out var node) ? node : null;

    internal BoundNode? NodeExactly(SyntaxView syntax) => NodeExactly(syntax.Node);

    private static SyntaxNode UnwrapParentheses(SyntaxNode syntax) =>
        syntax.Kind == SyntaxKind.ParenthesizedExpression && SyntaxView.Of(syntax) is ParenthesizedExpressionSyntax { Expression: { } inner }
            ? inner.Node
            : syntax;
}
