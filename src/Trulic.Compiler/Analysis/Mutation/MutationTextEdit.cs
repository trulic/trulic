using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Mutation;

/// <summary>A mutation variant written as an edit of the module's text (ADR 0051): the changes to the text, and the
/// part of a declaration they edit. <see cref="Apply"/> parses the edited text and gives the freshly parsed module
/// with the original module's resolved identity metadata preserved.</summary>
internal sealed class MutationTextEdit
{
    private readonly MutationSource _source;
    private readonly IReadOnlyList<TextChange> _written;
    private readonly Lazy<Resolved> _resolved;
    private Func<ParsedModule, BoundModule>? _preboundFactory;

    /// <summary>Attaches a pre-bound HIR factory registered into <see cref="HirBinder"/> when <see cref="Apply"/>
    /// materializes the edited <see cref="ParsedModule"/>.</summary>
    internal void SetPreboundCache(Func<ParsedModule, BoundModule> factory) => _preboundFactory = factory;

    /// <param name="intended">Each node the changes replace, with the <see cref="BoundNode"/> the operator means in its
    /// place: the HIR its label spells. The new parse must read so (<see cref="Apply"/>).</param>
    internal MutationTextEdit(
        MutationSource source, ParsedModule module, SyntaxNode declaration, MutationEditedPart part,
        IReadOnlyList<TextChange> changes, IReadOnlyList<(BoundNode Target, BoundNode Intended)> intended)
    {
        _source = source;
        _written = changes;
        Source = source.Source;
        Module = module;
        Declaration = declaration;
        Part = part;
        Intended = intended;
        _resolved = new Lazy<Resolved>(Resolve, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The text the changes refer to.</summary>
    public SourceModule Source { get; }

    /// <summary>The module the variant changes, as the generator read it.</summary>
    public ParsedModule Module { get; }

    /// <summary>The declaration of <see cref="Module"/> that holds the edit.</summary>
    public SyntaxNode Declaration { get; }

    public MutationEditedPart Part { get; }

    /// <summary>Each node the changes replace, and the <see cref="BoundNode"/> the operator means in its place.</summary>
    public IReadOnlyList<(BoundNode Target, BoundNode Intended)> Intended { get; }

    /// <summary>The changes the edit makes: the operator's, with a space where one would join the text beside it
    /// (<see cref="MutationSource.Separate"/>), and in parentheses where the new parse needs them to read as
    /// <see cref="Intended"/>. Worked out on the first read, as the variant's module is.</summary>
    public IReadOnlyList<TextChange> Changes => _resolved.Value.Changes;

    /// <summary>The edited text.</summary>
    public string Text => _resolved.Value.Text;

    /// <summary>The variant module. Throws when the edited text does not parse, holds no declaration where
    /// <see cref="Declaration"/> starts, or reads as another program than <see cref="Intended"/>: a variant is
    /// measured as the program its label names, or not at all.</summary>
    public ParsedModule Apply()
    {
        var parsed = _resolved.Value.ParsedModule;
        var result = parsed with { Name = Module.Name, ImplPaths = Module.ImplPaths };
        if (_preboundFactory is { } factory)
            HirBinder.CacheSingleModule(result, factory(result));
        return result;
    }

    private sealed record Resolved(IReadOnlyList<TextChange> Changes, string Text, ParsedModule ParsedModule);

    // The operator's changes, spaced; failing that, with each change that writes a whole value in parentheses. The
    // first whose parse reads as intended is the edit.
    private Resolved Resolve()
    {
        var written = DeclarationAt(Source.Module)
            ?? throw new InvalidOperationException($"The mutated declaration of {Module.Name} is not in the parse of its text.");
        string? first = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            IReadOnlyList<TextChange> candidate;
            if (attempt == 0)
            {
                candidate = _written;
            }
            else
            {
                candidate = _source.Parenthesized(_written);
                if (candidate.SequenceEqual(_written))
                    break;
            }
            var changes = _source.Separated(candidate, Declaration);
            var text = TextChange.Apply(Source.Text, changes);
            var (parsed, declaration, failure) = TryParseDeclaration(text, changes);
            failure ??= Misread(written, declaration!);
            if (failure is null)
                return new Resolved(changes, text, parsed!);
            first ??= failure;
        }
        var location = SyntaxView.Of(Declaration)?.Location ?? Declaration.Location;
        throw new InvalidOperationException(
            $"The mutation edit of {Module.Name} at {location.Line}:{location.Column} {first}.");
    }

    // Where the new parse reads otherwise than intended, or null. Both sides are lifted to untyped HIR for the edited
    // part alone and walked in lockstep via HirWalk.
    private string? Misread(DeclarationSyntax written, DeclarationSyntax edited)
    {
        var writtenPart = _source.CachedPart(Declaration, Part, written);
        var editedPart = Part.Bind(edited);
        if (writtenPart is null || editedPart is null)
            return "loses the edited part";
        var counterparts = new Dictionary<SyntaxNode, BoundNode>(ByReference.Instance);
        CollectCorrespondence(writtenPart, editedPart, counterparts);
        foreach (var (target, intended) in Intended)
        {
            if (!counterparts.TryGetValue(target.Syntax, out var counterpart))
                return $"loses the place of the edited {target.FormName}";
            if (AstShape.BoundDifference(intended, counterpart) is { } difference)
                return $"reads as another program: {difference}";
        }
        return null;
    }

    private static void CollectCorrespondence(
        BoundNode written, BoundNode edited, Dictionary<SyntaxNode, BoundNode> counterparts)
    {
        if (!written.Synthesized)
            counterparts[written.Syntax] = edited;
        if (written.GetType() != edited.GetType())
            return;
        var left = new List<BoundNode>(8);
        var right = new List<BoundNode>(8);
        HirWalk.AppendChildren(written, left);
        HirWalk.AppendChildren(edited, right);
        if (left.Count != right.Count)
            return;
        for (var i = 0; i < left.Count; i++)
            CollectCorrespondence(left[i], right[i], counterparts);
    }

    private (ParsedModule? Parsed, DeclarationSyntax? Declaration, string? Failure) TryParseDeclaration(
        string text, IReadOnlyList<TextChange> changes)
    {
        if (TrulicParser.TryReplaceDeclarationByGrammar(Source.Tree, Declaration, text, changes) is { } spliced
            && DeclarationAt(spliced) is { } splicedDecl)
        {
            return (spliced, splicedDecl, null);
        }
        var (parsed, diagnostics) = TrulicParser.TryParseByGrammar(text);
        if (parsed is null)
            return (null, null, $"does not parse: {diagnostics.FirstOrDefault(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)?.Message}");
        return DeclarationAt(parsed) is { } declaration
            ? (parsed, declaration, null)
            : (null, null, "loses the declaration");
    }

    /// <summary>The declaration of <paramref name="module"/> of the kind of <see cref="Declaration"/> that starts
    /// where it starts.</summary>
    internal DeclarationSyntax? DeclarationAt(ParsedModule module)
    {
        if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
            return null;
        var kind = Declaration.Kind;
        var location = SyntaxView.Of(Declaration)?.Location ?? Declaration.Location;
        var declarations = syntax.Declarations;
        for (var i = 0; i < declarations.Count; i++)
        {
            if (declarations[i].Kind == kind && Equals(declarations[i].Location, location))
                return declarations[i];
        }
        return null;
    }

    private sealed class ByReference : IEqualityComparer<SyntaxNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(SyntaxNode? x, SyntaxNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(SyntaxNode obj) => RuntimeHelpers.GetHashCode(obj);
    }
}

/// <summary>The part of a declaration that a text edit changes: a function's body, one or all of the declaration's own
/// <c>check</c> clauses, or the declaration's <c>transitions</c> block (<see cref="Transitions"/>).</summary>
internal abstract record MutationEditedPart
{
    private MutationEditedPart()
    {
    }

    /// <summary>Binds this part of <paramref name="declaration"/> to untyped HIR for structural comparison against the
    /// operator's intended <see cref="BoundNode"/>, or null when the declaration does not carry this part.</summary>
    public abstract BoundNode? Bind(DeclarationSyntax declaration);

    public sealed record Body : MutationEditedPart
    {
        public override BoundNode? Bind(DeclarationSyntax declaration) =>
            declaration is FunctionDeclarationSyntax { Body: { } body } ? StructuralHir.Block(body) : null;
    }

    public sealed record Check(int Index) : MutationEditedPart
    {
        public override BoundNode? Bind(DeclarationSyntax declaration) =>
            ChecksOf(declaration) is { } checks && Index >= 0 && Index < checks.Count
                ? StructuralHir.Check(checks[Index])
                : null;
    }

    /// <summary>Every <c>check</c> clause of the declaration, for an edit of their order.</summary>
    public sealed record Checks : MutationEditedPart
    {
        public override BoundNode? Bind(DeclarationSyntax declaration) =>
            ChecksOf(declaration) is { } checks
                ? new BoundErrorExpr(Synthesis.NoSyntax, null, [.. checks.SelectMany(clause =>
                {
                    var check = StructuralHir.Check(clause);
                    return new[] { check.Condition, check.Rejects };
                })]) { Synthesized = true }
                : null;
    }

    private static IReadOnlyList<CheckClauseSyntax>? ChecksOf(DeclarationSyntax declaration) => declaration switch
    {
        FunctionDeclarationSyntax function => function.Checks,
        TypeAliasDeclarationSyntax alias => alias.Checks,
        ShapeDeclarationSyntax shape => shape.Checks,
        EntityDeclarationSyntax entity => entity.Checks,
        _ => null,
    };

    /// <summary>The <c>transitions</c> block of a shape, entity or union.</summary>
    public sealed record Transitions : MutationEditedPart
    {
        public override BoundNode? Bind(DeclarationSyntax declaration)
        {
            var block = declaration switch
            {
                ShapeDeclarationSyntax shape => shape.Transitions,
                EntityDeclarationSyntax entity => entity.Transitions,
                UnionDeclarationSyntax union => union.Transitions,
                _ => null,
            };
            return block is null ? null : StructuralHir.Transitions(block);
        }
    }
}

/// <summary>Lifts a single CST declaration part into untyped HIR for structural verification of mutation edits without
/// running semantic analysis over the module.</summary>
internal static class StructuralHir
{
    internal static BoundBlock Block(BlockSyntax block) => new(
        block.Node, null,
        [.. block.Statements.Select(Statement)],
        null);

    internal static BoundCheck Check(CheckClauseSyntax check) => new(
        check.Node,
        check.Label,
        check.Condition is null ? MissingExpr(check.Location) : Expression(check.Condition),
        check.RejectsExpr is null ? MissingExpr(check.Location) : Expression(check.RejectsExpr),
        check.Because);

    internal static BoundTransitions Transitions(TransitionsBlockSyntax block)
    {
        ImmutableArray<BoundFieldInit>? initRecord = block.InitRecord is null
            ? null
            : [.. block.InitRecord.Select(FieldInit)];
        return new BoundTransitions(
            block.Node,
            block.TargetField,
            [.. block.Capabilities],
            block.InitState,
            initRecord,
            [.. block.Entries.Select(TransitionEntry)],
            ImmutableArray<BoundNeverTransition>.Empty,
            [.. block.Handles.Select(g => new BoundHandlesGroup(
                g.Node,
                g.Union is { } u ? TypeRef(u) : MissingTypeRef(g.Location),
                [.. g.Facts.Select(FactEntry)],
                null))],
            ImmutableArray<BoundVerify>.Empty,
            ImmutableArray<BoundForall>.Empty,
            block.WholeRecord,
            Decorated: false,
            Decorating: false);
    }

    private static BoundTransitionEntry TransitionEntry(TransitionSyntax entry) => new(
        entry.Node,
        entry.Name ?? "",
        ImmutableArray<BoundParameter>.Empty,
        [.. entry.Arrows.Select(TransitionArrow)],
        entry.Clauses is null ? null : TransitionArrow(entry.Clauses),
        null,
        null,
        entry.OtherwiseRejects is null ? null : Expression(entry.OtherwiseRejects),
        null,
        null);

    private static BoundTransitionEntry FactEntry(FactSyntax fact) => new(
        fact.Node,
        fact.Name ?? "",
        ImmutableArray<BoundParameter>.Empty,
        [.. fact.Arrows.Select(TransitionArrow)],
        null,
        null,
        null,
        null,
        null,
        fact.Binding);

    private static BoundTransitionArrow TransitionArrow(TransitionArrowSyntax arrow)
    {
        var hasSourcePatterns = arrow.Sources.Any(p =>
            p is not (NameExpressionSyntax or NamePatternSyntax or CasePatternSyntax { Parts.Count: 1 }));
        ImmutableArray<BoundPattern> sourcePatterns = hasSourcePatterns
            ? [.. arrow.Sources.Select(p => Pattern(p, topLevel: true))]
            : ImmutableArray<BoundPattern>.Empty;
        return new BoundTransitionArrow(
            arrow.Node,
            [.. arrow.SourceVariants],
            sourcePatterns,
            arrow.TargetVariant is null ? null : Expression(arrow.TargetVariant),
            arrow.Guard is null ? null : Expression(arrow.Guard),
            [.. arrow.Checks.Select(Check)],
            [.. arrow.WithUpdates.Select(FieldInit)],
            [.. arrow.Fulfills],
            arrow.StatedRationale,
            arrow.FromInit,
            arrow.FromAny) { Events = [.. arrow.Events.Select(Expression)] };
    }

    private static BoundTypeRef TypeRef(TypeReferenceSyntax type) => new(type.Node, null);

    private static BoundFieldInit FieldInit(FieldAssignmentSyntax field) => new(
        field.Node,
        null,
        [.. field.Path],
        field.Key is null ? null : Expression(field.Key),
        field.Value is null ? MissingExpr(field.Location) : Expression(field.Value));

    private static BoundExpr Expression(SyntaxView node)
    {
        node = UnwrapParens(node);
        var syntax = node.Node;
        switch (node)
        {
            case LiteralExpressionSyntax literal:
                return new BoundLiteral(syntax, null, literal.LiteralKind, literal.RawValue ?? "");
            case LiteralPatternSyntax literalPat:
                return new BoundLiteral(syntax, null, literalPat.LiteralKind, literalPat.RawValue ?? "");
            case ItExpressionSyntax:
                return new BoundIt(syntax, null, null);
            case NameExpressionSyntax id:
                return new BoundUnresolvedReference(syntax, null, id.Name ?? "");
            case NamePatternSyntax idPat:
                return new BoundUnresolvedReference(syntax, null, idPat.Name ?? "");
            case WildcardPatternSyntax:
                return new BoundUnresolvedReference(syntax, null, "_");
            case CasePatternSyntax { Parts.Count: 1 } singleCase:
                return new BoundUnresolvedReference(syntax, null, singleCase.Parts[0]);
            case CasePatternSyntax { Parts.Count: > 1 } multiCase:
                return new BoundPath(syntax, null, [.. multiCase.Parts], null, null);
            case QualifiedNameExpressionSyntax { Parts: ["self", var field] }:
                return new BoundFieldReference(syntax, null, field, new BoundFieldSymbol(field), WrittenWithSelf: true);
            case QualifiedNameExpressionSyntax path:
                return new BoundPath(syntax, null, [.. path.Parts], null, null);
            case MemberAccessExpressionSyntax { Object: NameExpressionSyntax { Name: "self" } self } member:
                return new BoundFieldReference(syntax, null, member.MemberName ?? "", new BoundFieldSymbol(member.MemberName ?? ""), WrittenWithSelf: true)
                {
                    SelfObject = Expression(self),
                };
            case MemberAccessExpressionSyntax member:
                return new BoundMemberAccess(
                    syntax, null,
                    member.Object is null ? MissingExpr(member.Location) : Expression(member.Object),
                    member.MemberName ?? "", null);
            case MemberAccessPatternSyntax memberPat:
                return new BoundMemberAccess(
                    syntax, null,
                    memberPat.Object is null ? MissingExpr(memberPat.Location) : Expression(memberPat.Object),
                    memberPat.MemberName ?? "", null);
            case BinaryExpressionSyntax binary:
                return new BoundBinary(
                    syntax, null,
                    binary.Left is null ? MissingExpr(binary.Location) : Expression(binary.Left),
                    binary.Operator ?? "",
                    binary.Right is null ? MissingExpr(binary.Location) : Expression(binary.Right));
            case BinaryPatternSyntax binaryPat:
                return new BoundBinary(
                    syntax, null,
                    binaryPat.Left is null ? MissingExpr(binaryPat.Location) : Expression(binaryPat.Left),
                    binaryPat.Operator ?? "",
                    binaryPat.Right is null ? MissingExpr(binaryPat.Location) : Expression(binaryPat.Right));
            case UnaryExpressionSyntax unary:
                return new BoundUnary(
                    syntax, null, unary.Operator ?? "",
                    unary.Operand is null ? MissingExpr(unary.Location) : Expression(unary.Operand));
            case UnaryPatternSyntax { FoldedSignedLiteral: { } folded }:
                return new BoundLiteral(syntax, null, folded.Kind, folded.RawValue);
            case UnaryPatternSyntax unaryPat:
                return new BoundUnary(
                    syntax, null, unaryPat.Operator ?? "",
                    unaryPat.Operand is null ? MissingExpr(unaryPat.Location) : Expression(unaryPat.Operand));
            case CallExpressionSyntax call:
                return new BoundCall(
                    syntax, null,
                    call.Target is null ? MissingExpr(call.Location) : Expression(call.Target),
                    [.. call.Arguments.Select(Expression)], null, null, null);
            case IndexExpressionSyntax index:
                return new BoundIndex(
                    syntax, null,
                    index.Collection is null ? MissingExpr(index.Location) : Expression(index.Collection),
                    index.Index is null ? MissingExpr(index.Location) : Expression(index.Index));
            case FieldAssignmentSyntax field:
                return FieldInit(field);
            case IndexedFieldAssignmentSyntax indexed:
                return new BoundIndexedFieldUpdate(
                    syntax, null,
                    [.. indexed.Segments.Select(segment => new BoundPathSegment(
                        segment.Node, segment.FieldName ?? "", segment.Index is null ? null : Expression(segment.Index)))],
                    indexed.Value is null ? MissingExpr(indexed.Location) : Expression(indexed.Value));
            case WithExpressionSyntax with:
                return new BoundWith(
                    syntax, null,
                    with.Base is null ? MissingExpr(with.Location) : Expression(with.Base),
                    [.. with.Assignments.Select(Expression)]);
            case MatchExpressionSyntax match:
                return new BoundMatch(
                    syntax, null,
                    match.Subject is null ? MissingExpr(match.Location) : Expression(match.Subject),
                    [.. match.Arms.Select(arm => new BoundMatchArm(
                        arm.Node,
                        arm.Pattern is null ? MissingPattern(arm.Location) : Pattern(arm.Pattern, topLevel: true),
                        arm.Guard is null ? null : Expression(arm.Guard),
                        arm.Body is null ? MissingExpr(arm.Location) : Expression(arm.Body)))],
                    MatchArmSubsumption.DecisionOf(match, null));
            case TableExpressionSyntax table:
                return new BoundTable(
                    syntax, null,
                    [.. table.InputVars.Select(Expression)],
                    [.. table.Rows.Select(row => new BoundTableRow(
                        row.Node,
                        [.. row.Patterns.Select(p => Pattern(p, topLevel: true))],
                        row.Result is null ? MissingExpr(row.Location) : Expression(row.Result)))]);
            case ConstructExpressionSyntax { Type.Name: "Map" } map when map.Assignments.All(a => a.IsMapEntry):
                return new BoundMap(syntax, null, TypeRef(map.Type!), [.. map.Assignments.Select(FieldInit)]);
            case ConstructExpressionSyntax construct:
                return new BoundRecord(
                    syntax, null,
                    construct.Type is { } t ? TypeRef(t) : MissingTypeRef(construct.Location),
                    [.. construct.Assignments.Select(FieldInit)],
                    construct.Bare);
            case SomeExpressionSyntax some:
                return new BoundSome(syntax, null, some.Value is null ? MissingExpr(some.Location) : Expression(some.Value));
            case NoneExpressionSyntax:
                return new BoundNone(syntax, null);
            case TernaryExpressionSyntax conditional:
                return new BoundConditional(
                    syntax, null,
                    conditional.Condition is null ? MissingExpr(conditional.Location) : Expression(conditional.Condition),
                    conditional.ThenBranch is null ? MissingExpr(conditional.Location) : Expression(conditional.ThenBranch),
                    conditional.ElseBranch is null ? MissingExpr(conditional.Location) : Expression(conditional.ElseBranch));
            case ListExpressionSyntax list:
                return new BoundList(syntax, null, [.. list.Elements.Select(Expression)]);
            case ListPatternSyntax listPat:
                return new BoundList(syntax, null, [.. listPat.Elements.Select(Expression)]);
            case LambdaExpressionSyntax lambda:
                return new BoundLambda(
                    syntax, null, BoundLambda.Untyped(lambda.Parameters),
                    lambda.Body is null ? MissingExpr(lambda.Location) : Expression(lambda.Body));
            case RoundedExpressionSyntax rounded:
                return new BoundRounded(
                    syntax, null,
                    rounded.Operand is null ? MissingExpr(rounded.Location) : Expression(rounded.Operand),
                    rounded.RoundingMode ?? "", rounded.DecimalPlaces,
                    rounded.Increment is null ? null : Expression(rounded.Increment));
            case BlockSyntax block:
                return Block(block);
            case ExpressionStatementSyntax exprStmt:
                return new BoundBlock(
                    syntax, null, [],
                    exprStmt.Expression is null ? MissingExpr(exprStmt.Location) : Expression(exprStmt.Expression));
            case LetStatementSyntax or ReturnStatementSyntax or RejectStatementSyntax or EmitStatementSyntax or IfStatementSyntax:
                return new BoundBlock(syntax, null, [Statement(node)], null);
            default:
                return new BoundErrorExpr(syntax, null, [.. SyntaxWalk.Children(node).Select(Expression)]);
        }
    }

    private static BoundStmt Statement(SyntaxView statement) => statement switch
    {
        LetStatementSyntax let => new BoundLet(
            let.Node, let.Name ?? "", let.TypeAnnotation is null ? null : TypeRef(let.TypeAnnotation),
            let.Value is null ? MissingExpr(let.Location) : Expression(let.Value), null),
        ReturnStatementSyntax @return => new BoundReturn(
            @return.Node, @return.Value is null ? MissingExpr(@return.Location) : Expression(@return.Value)),
        RejectStatementSyntax reject => new BoundReject(
            reject.Node, reject.Error is null ? MissingExpr(reject.Location) : Expression(reject.Error)),
        EmitStatementSyntax emit => new BoundEmit(
            emit.Node, emit.Event is null ? MissingExpr(emit.Location) : Expression(emit.Event)),
        IfStatementSyntax @if => new BoundIf(
            @if.Node,
            @if.Condition is null ? MissingExpr(@if.Location) : Expression(@if.Condition),
            @if.ThenBlock is null ? EmptyBlock(@if.Location) : Block(@if.ThenBlock),
            @if.ElseBlock is { } elseBlock
                ? Block(elseBlock)
                : @if.ElseIf is { } elseIf
                    ? new BoundBlock(Synthesis.NoSyntax, null, [Statement(elseIf)], null)
                    {
                        Synthesized = true,
                        SynthesizedAt = elseIf.Location,
                        SynthesizedEnd = elseIf.End,
                    }
                    : null),
        ExpressionStatementSyntax expression => new BoundExpressionStatement(
            expression.Node, expression.Expression is null ? MissingExpr(expression.Location) : Expression(expression.Expression)),
        _ => new BoundExpressionStatement(statement.Node, Expression(statement)),
    };

    private static BoundPattern Pattern(SyntaxView pattern, bool topLevel = false)
    {
        pattern = UnwrapParens(pattern);
        var syntax = pattern.Node;
        switch (pattern)
        {
            case WildcardPatternSyntax or NameExpressionSyntax { Name: "_" }:
                return new BoundWildcardPattern(syntax, null, null);
            case NamePatternSyntax { Name: { } topName } id when topLevel && topName != "_" && HirReader.IsValueName(topName):
                return new BoundAsPattern(
                    syntax, null, null,
                    new BoundWildcardPattern(Synthesis.NoSyntax, null, null) { Synthesized = true, SynthesizedAt = id.Location },
                    new BoundBinderPattern(Synthesis.NoSyntax, null, null, topName, null) { Synthesized = true, SynthesizedAt = id.Location, SynthesizedEnd = id.End });
            case NameExpressionSyntax { Name: { } topExprName } exprId when topLevel && topExprName != "_" && HirReader.IsValueName(topExprName):
                return new BoundAsPattern(
                    syntax, null, null,
                    new BoundWildcardPattern(Synthesis.NoSyntax, null, null) { Synthesized = true, SynthesizedAt = exprId.Location },
                    new BoundBinderPattern(Synthesis.NoSyntax, null, null, topExprName, null) { Synthesized = true, SynthesizedAt = exprId.Location, SynthesizedEnd = exprId.End });
            case NamePatternSyntax { Name: { } name } when HirReader.IsValueName(name):
                return new BoundBinderPattern(syntax, null, null, name, null);
            case NameExpressionSyntax { Name: { } exprName } when HirReader.IsValueName(exprName):
                return new BoundBinderPattern(syntax, null, null, exprName, null);
            case NamePatternSyntax { Name: { } caseName }:
                return new BoundVariantPattern(syntax, null, null, caseName, null, null, []);
            case NameExpressionSyntax { Name: { } exprCaseName }:
                return new BoundVariantPattern(syntax, null, null, exprCaseName, null, null, []);
            case CasePatternSyntax { Parts.Count: > 0 } casePat:
                return new BoundVariantPattern(syntax, null, null, casePat.Parts[casePat.Parts.Count - 1], null, null, []);
            case QualifiedNameExpressionSyntax { Parts.Count: > 0 } path:
                return new BoundVariantPattern(syntax, null, null, path.Parts[path.Parts.Count - 1], null, null, []);
            case CasePayloadPatternSyntax payload:
                return new BoundVariantPattern(
                    syntax, null, null,
                    MatchArmSubsumption.VariantName(payload) ?? HirBinder.CaseName(payload.Target),
                    null,
                    payload.Target is null ? null : Expression(payload.Target),
                    [.. payload.Arguments.Select(a => Pattern(a))]);
            case CallExpressionSyntax call:
                return new BoundVariantPattern(
                    syntax, null, null,
                    MatchArmSubsumption.VariantName(call) ?? HirBinder.CaseName(call.Target),
                    null,
                    call.Target is null ? null : Expression(call.Target),
                    [.. call.Arguments.Select(a => Pattern(a))]);
            case RecordPatternSyntax record:
                return RecordPattern(
                    syntax, record.Bare || record.Type is null ? null : TypeRef(record.Type), record.Fields);
            case ConstructExpressionSyntax construct:
                return RecordPattern(
                    syntax, construct.Bare || construct.Type is null ? null : TypeRef(construct.Type), construct.Assignments);
            case SomePatternSyntax some:
                return new BoundSomePattern(
                    syntax, null, null,
                    some.Value is { } someVal ? Pattern(someVal) : MissingPattern(some.Location));
            case SomeExpressionSyntax someExpr:
                return new BoundSomePattern(
                    syntax, null, null,
                    someExpr.Value is { } someExprVal ? Pattern(someExprVal) : MissingPattern(someExpr.Location));
            case NonePatternSyntax or NoneExpressionSyntax:
                return new BoundNonePattern(syntax, null, null);
            case LiteralPatternSyntax or LiteralExpressionSyntax
                or UnaryPatternSyntax { FoldedSignedLiteral: not null }
                or UnaryPatternSyntax { Operand: LiteralPatternSyntax }
                or UnaryExpressionSyntax { Operand: LiteralExpressionSyntax }:
                return new BoundLiteralPattern(syntax, null, null, Expression(pattern));
            case ComparisonPatternSyntax comparison:
                return new BoundComparisonPattern(
                    syntax, null, null,
                    new BoundUnresolvedReference(Synthesis.NoSyntax, null, "_") { Synthesized = true, SynthesizedAt = comparison.Location },
                    comparison.Operator ?? "",
                    comparison.Right is null ? MissingExpr(comparison.Location) : Expression(comparison.Right));
            case BinaryPatternSyntax { Operator: ">" or ">=" or "<" or "<=" } cmp:
                return new BoundComparisonPattern(
                    syntax, null, null,
                    cmp.Left is null ? MissingExpr(cmp.Location) : Expression(cmp.Left),
                    cmp.Operator!,
                    cmp.Right is null ? MissingExpr(cmp.Location) : Expression(cmp.Right));
            case BinaryExpressionSyntax { Operator: ">" or ">=" or "<" or "<=" } cmp:
                return new BoundComparisonPattern(
                    syntax, null, null,
                    cmp.Left is null ? MissingExpr(cmp.Location) : Expression(cmp.Left),
                    cmp.Operator!,
                    cmp.Right is null ? MissingExpr(cmp.Location) : Expression(cmp.Right));
            case BoundCasePatternSyntax binding:
                return BoundCasePattern(binding);
            case TypeCasePatternSyntax typeCase:
                return new BoundTypeCasePattern(
                    syntax, null, null,
                    typeCase.Type is { } writtenType ? TypeRef(writtenType) : MissingTypeRef(typeCase.Location));
            default:
                return new BoundValuePattern(syntax, null, null, Expression(pattern));
        }
    }

    private static BoundAsPattern BoundCasePattern(BoundCasePatternSyntax binding)
    {
        var binder = new BoundBinderPattern(Synthesis.NoSyntax, null, null, binding.Name ?? "", null)
        {
            Synthesized = true,
            SynthesizedAt = binding.NameLocation ?? binding.Location,
            SynthesizedEnd = binding.NameSpan?.End,
        };
        if (binding.Arguments is { } boundArgs)
        {
            var inner = new BoundVariantPattern(
                Synthesis.NoSyntax, null, null,
                MatchArmSubsumption.VariantName(binding) ?? HirBinder.CaseName(binding.Case),
                null,
                binding.Case is null ? null : Expression(binding.Case),
                [.. boundArgs.Select(a => Pattern(a))])
            {
                Synthesized = true,
                SynthesizedAt = binding.Location,
                SynthesizedEnd = binding.End,
            };
            return new BoundAsPattern(binding.Node, null, null, inner, binder);
        }
        if (binding.Fields is { } boundFields)
        {
            var inner = RecordPattern(Synthesis.NoSyntax, RecordHeadFromCase(binding.Case), boundFields) with
            {
                Synthesized = true,
                SynthesizedAt = binding.Location,
                SynthesizedEnd = binding.End,
            };
            return new BoundAsPattern(binding.Node, null, null, inner, binder);
        }
        var casePattern = binding.Case is null ? MissingPattern(binding.Location) : Pattern(binding.Case);
        return new BoundAsPattern(binding.Node, null, null, casePattern, binder);
    }

    private static BoundTypeRef? RecordHeadFromCase(SyntaxView? caseView)
    {
        if (caseView is null)
            return null;
        if (caseView is TypeCasePatternSyntax { Type: { } type })
            return TypeRef(type);
        var spelled = caseView switch
        {
            CasePatternSyntax c => c.Spelling(),
            NamePatternSyntax n => n.Name ?? "",
            NameExpressionSyntax n => n.Name ?? "",
            QualifiedNameExpressionSyntax q => q.Spelling(),
            _ => "",
        };
        var boundType = spelled.Length > 0
            ? BoundType.Named(TypeName.Simple(spelled), new BoundTypeIdentity.BuiltIn(spelled), [], caseView.Location)
            : null;
        return new BoundTypeRef(Synthesis.NoSyntax, boundType)
        {
            Synthesized = true,
            SynthesizedAt = caseView.Location,
            SynthesizedEnd = caseView.End,
        };
    }

    private static BoundRecordPattern RecordPattern(
        SyntaxNode syntax, BoundTypeRef? head, IReadOnlyList<FieldAssignmentSyntax> fields)
    {
        var hasDotted = false;
        for (var i = 0; i < fields.Count; i++)
        {
            if (fields[i].Path.Count > 1)
            {
                hasDotted = true;
                break;
            }
        }
        if (!hasDotted)
        {
            return new BoundRecordPattern(
                syntax, null, null, head,
                [.. fields.Select(f => new BoundRecordPatternField(
                    f.Node, [.. f.Path],
                    f.Value is null ? MissingPattern(f.Location) : Pattern(f.Value)))]);
        }

        var items = fields.Select(f => (Field: f, Path: f.Path, Value: f.Value)).ToList();
        return new BoundRecordPattern(syntax, null, null, head, BuildRecordPatternFields(items));
    }

    private static ImmutableArray<BoundRecordPatternField> BuildRecordPatternFields(
        List<(FieldAssignmentSyntax Field, IReadOnlyList<string> Path, SyntaxView? Value)> items)
    {
        var result = ImmutableArray.CreateBuilder<BoundRecordPatternField>();
        var seenHeads = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item.Path.Count < 2)
            {
                var valuePattern = item.Value is null ? MissingPattern(item.Field.Location) : Pattern(item.Value);
                var boundField = item.Path.Count == item.Field.Path.Count
                    ? new BoundRecordPatternField(item.Field.Node, [.. item.Path], valuePattern)
                    : new BoundRecordPatternField(Synthesis.NoSyntax, [.. item.Path], valuePattern)
                    {
                        Synthesized = true,
                        SynthesizedAt = item.Field.Location,
                    };
                result.Add(boundField);
                continue;
            }
            var head = item.Path[0];
            if (!seenHeads.Add(head))
                continue;
            var tails = new List<(FieldAssignmentSyntax Field, IReadOnlyList<string> Path, SyntaxView? Value)>();
            foreach (var other in items)
            {
                if (other.Path.Count > 1 && string.Equals(other.Path[0], head, StringComparison.Ordinal))
                    tails.Add((other.Field, other.Path.Skip(1).ToArray(), other.Value));
            }
            var nested = new BoundRecordPattern(Synthesis.NoSyntax, null, null, null, BuildRecordPatternFields(tails))
            {
                Synthesized = true,
                SynthesizedAt = item.Field.Location,
            };
            result.Add(new BoundRecordPatternField(Synthesis.NoSyntax, [head], nested)
            {
                Synthesized = true,
                SynthesizedAt = item.Field.Location,
            });
        }
        return result.ToImmutable();
    }

    private static SyntaxView UnwrapParens(SyntaxView node)
    {
        while (true)
        {
            if (node is ParenthesizedExpressionSyntax { Expression: { } innerExpr })
                node = innerExpr;
            else if (node is ParenthesizedPatternSyntax { Pattern: { } innerPat })
                node = innerPat;
            else
                return node;
        }
    }

    private static BoundTypeRef MissingTypeRef(SourceLocation location) =>
        new(Synthesis.NoSyntax, null) { Synthesized = true, SynthesizedAt = location };

    private static BoundErrorExpr MissingExpr(SourceLocation location) =>
        new(Synthesis.NoSyntax, null, []) { Synthesized = true, SynthesizedAt = location };

    private static BoundBlock EmptyBlock(SourceLocation location) =>
        new(Synthesis.NoSyntax, null, [], null) { Synthesized = true, SynthesizedAt = location };

    private static BoundWildcardPattern MissingPattern(SourceLocation location) =>
        new(Synthesis.NoSyntax, null, null) { Synthesized = true, SynthesizedAt = location };
}

/// <summary>The text of the module the generator mutates, and the edits of it that the operators write. A site's
/// <see cref="BoundNode.Syntax"/> is its lossless CST node directly; a synthesized node has no text of its own, so an
/// edit of it is null.</summary>
internal sealed class MutationSource
{
    private readonly Lazy<IReadOnlyList<Token>> _tokens;
    private readonly Lazy<HashSet<SourceSpan>> _values;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<SyntaxNode, (string Text, IReadOnlyList<Token> Tokens)> _declSlices = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(SyntaxNode Declaration, MutationEditedPart Part), BoundNode?> _writtenParts = new();

    public MutationSource(SourceModule source)
    {
        Source = source;
        _values = new Lazy<HashSet<SourceSpan>>(() => Values(source.Tree));
        _tokens = new Lazy<IReadOnlyList<Token>>(() => Lexer.Tokenize(source.Text).Tokens);
    }

    internal BoundNode? CachedPart(SyntaxNode declaration, MutationEditedPart part, DeclarationSyntax written) =>
        _writtenParts.GetOrAdd((declaration, part), key => key.Part.Bind(written));

    public SourceModule Source { get; }

    /// <summary>True when a node of <paramref name="module"/> is a node of <see cref="Source"/>'s tree: the module
    /// is that parse, or the analysis of it. A module parsed apart from the text shares no tree with it, and no site
    /// of it would find its text.</summary>
    public bool Holds(BoundModule module)
    {
        if (module.Declarations.IsEmpty)
            return true;
        foreach (var node in module.AllNodes())
            if (!node.Synthesized)
                return ReferenceEquals(node.Syntax.Tree, Source.Tree);
        return ReferenceEquals(module.SyntaxTree, Source.Tree);
    }

    /// <summary><paramref name="changes"/> of <see cref="Source"/>, with a space where a change would join the text
    /// beside it (<see cref="Separate"/>).</summary>
    public IReadOnlyList<TextChange> Separated(IReadOnlyList<TextChange> changes, SyntaxNode? declaration = null)
    {
        if (TryFastSeparated(Source.Text, changes) is { } fast)
            return fast;
        if (declaration is not null)
        {
            var declSpan = declaration.Span;
            var fullSpan = declaration.FullSpan;
            var inside = true;
            for (var i = 0; i < changes.Count; i++)
            {
                var span = changes[i].Span;
                if (span.Start < declSpan.Start || span.End > declSpan.End)
                {
                    inside = false;
                    break;
                }
            }
            if (inside && fullSpan.Length > 0 && fullSpan.End <= Source.Text.Length)
            {
                var (sliceText, sliceTokens) = _declSlices.GetOrAdd(declaration, decl =>
                {
                    var text = Source.Text.Substring(decl.FullSpan.Start, decl.FullSpan.Length);
                    return (text, Lexer.Tokenize(text).Tokens);
                });
                var offset = fullSpan.Start;
                var relative = new TextChange[changes.Count];
                for (var i = 0; i < changes.Count; i++)
                    relative[i] = new TextChange(new SourceSpan(changes[i].Span.Start - offset, changes[i].Span.Length), changes[i].NewText);
                var separated = Separate(sliceText, sliceTokens, relative);
                var shifted = new TextChange[separated.Count];
                for (var i = 0; i < separated.Count; i++)
                    shifted[i] = new TextChange(new SourceSpan(separated[i].Span.Start + offset, separated[i].Span.Length), separated[i].NewText);
                return shifted;
            }
        }
        return Separate(Source.Text, _tokens.Value, changes);
    }

    // Fast path when every change sits strictly between token-separating delimiters/whitespace and contains no
    // comment or string syntax that could swallow surrounding text.
    private static IReadOnlyList<TextChange>? TryFastSeparated(string text, IReadOnlyList<TextChange> changes)
    {
        if (changes.Count == 0)
            return changes;
        var sorted = changes.Count == 1
            ? changes
            : [.. changes.OrderBy(c => c.Span.Start).ThenBy(c => c.Span.Length == 0 ? 0 : 1)];
        var prevEnd = -1;
        for (var i = 0; i < sorted.Count; i++)
        {
            var change = sorted[i];
            var start = change.Span.Start;
            var end = change.Span.End;
            if (start < prevEnd || start < 0 || end > text.Length)
                return null;
            prevEnd = end;
            var replacement = change.NewText;
            for (var j = 0; j < replacement.Length; j++)
            {
                if (replacement[j] is '/' or '*' or '"' or '\'' or '\\' or '\n' or '\r')
                    return null;
            }
            var leftSafe = start == 0 || IsSafeLeftBoundary(text[start - 1], replacement);
            var rightSafe = end == text.Length || IsSafeRightBoundary(text[end], replacement.Length == 0);
            if (!leftSafe || !rightSafe)
                return null;
            // Reject when a replacement touches a leading/trailing dot on an adjacent token (e.g., `1` before `.2`).
            if (replacement.Length > 0 && (replacement[0] == '.' || replacement[replacement.Length - 1] == '.'))
                return null;
        }
        return sorted;

        static bool IsSafeLeftBoundary(char c, string replacement) =>
            c is ' ' or '\t' or '\n' or '\r'
            || (replacement.Length > 0 && (c is '(' or '[' or '{' or ','
                || (c == '.' && (char.IsLetter(replacement[0]) || replacement[0] == '_'))));

        static bool IsSafeRightBoundary(char c, bool isEmpty) =>
            c is ' ' or '\t' or '\n' or '\r' || (!isEmpty && c is ')' or ']' or '}' or ',');
    }

    /// <summary><paramref name="changes"/> with each change that writes a whole value, in place of a value written
    /// in the text, in parentheses: the fix for a value that reads otherwise in its new place.</summary>
    public IReadOnlyList<TextChange> Parenthesized(IReadOnlyList<TextChange> changes) =>
        [.. changes.Select(change =>
            _values.Value.Contains(change.Span) && change.NewText.Trim() is { Length: > 0 } written
                && !(written.StartsWith("(", StringComparison.Ordinal) && written.EndsWith(")", StringComparison.Ordinal) && Encloses(written))
                ? change with { NewText = $"({written})" }
                : change)];

    // The spans of the values written in the text.
    private static HashSet<SourceSpan> Values(SyntaxTree tree)
    {
        var values = new HashSet<SourceSpan>();
        foreach (var node in tree.Root.DescendantNodesAndSelf())
            if (SyntaxViews.IsValue(node.Kind))
                values.Add(node.Span);
        return values;
    }

    // `(a) + (b)` starts and ends with a parenthesis that do not pair.
    private static bool Encloses(string written)
    {
        var depth = 0;
        for (var i = 0; i < written.Length; i++)
        {
            depth += written[i] == '(' ? 1 : written[i] == ')' ? -1 : 0;
            if (depth == 0 && i < written.Length - 1)
                return false;
        }
        return true;
    }

    /// <summary><paramref name="changes"/> of <paramref name="text"/>, lexed as <paramref name="tokens"/>, with a
    /// space on each side where the new text would lex into other tokens with the text beside it: <c>/</c> before
    /// <c>/* … */</c> would open a line comment, <c>&lt;</c> before <c>=</c> would read as <c>&lt;=</c>, a digit
    /// before <c>.1</c> as one number, a name before a name as one name. The edited text is lexed whole, since how a
    /// token lexes can depend on the one before it: each of its tokens must lie in the new text of a change or
    /// outside every change, the tokens outside must be the original's, in their places, and the tokens in a change
    /// must be the ones its new text lexes to alone, so a comment cannot take the new text in. A side that breaks this
    /// gets a space; if a change still joins its neighbours, every change gets a space on both sides. A space never
    /// joins two tokens.</summary>
    internal static IReadOnlyList<TextChange> Separate(string text, IReadOnlyList<Token> tokens, IReadOnlyList<TextChange> changes)
    {
        // In the order TextChange.Apply writes them: an insertion at an offset before a replacement that starts there,
        // as the `)` that closes an operand goes before the operator written right after it.
        var attempt = changes.OrderBy(change => change.Span.Start).ThenBy(change => change.Span.Length == 0 ? 0 : 1).ToList();
        for (var round = 0; round < 3; round++)
        {
            var joined = Joined(text, tokens, attempt);
            if (joined.Count == 0)
                return attempt;
            for (var k = 0; k < attempt.Count; k++)
            {
                var (left, right) = round == 0 ? (joined.Contains((k, false)), joined.Contains((k, true))) : (true, true);
                if (attempt[k].NewText.Length == 0)
                    attempt[k] = left || right ? attempt[k] with { NewText = " " } : attempt[k];
                else
                    attempt[k] = attempt[k] with { NewText = (left ? " " : "") + attempt[k].NewText + (right ? " " : "") };
            }
        }
        throw new InvalidOperationException(
            $"The mutation edit at offset {attempt[0].Span.Start} joins the tokens beside it.");
    }

    // The sides of `changes` (index, right side) where the edited text lexes into other tokens than its parts.
    private static HashSet<(int Change, bool Right)> Joined(string text, IReadOnlyList<Token> tokens, List<TextChange> changes)
    {
        var joined = new HashSet<(int, bool)>();
        // Each change's new text in the edited text, and the shift it gives the text after it.
        var spans = new List<(int Start, int End)>(changes.Count);
        var shift = 0;
        foreach (var change in changes)
        {
            spans.Add((change.Span.Start + shift, change.Span.Start + shift + change.NewText.Length));
            shift += change.NewText.Length - change.Span.Length;
        }
        int Moved(int offset)
        {
            var moved = offset;
            for (var k = 0; k < changes.Count && changes[k].Span.End <= offset; k++)
                moved += changes[k].NewText.Length - changes[k].Span.Length;
            return moved;
        }
        // The side a stray or missing token at `offset` of the edited text is put down to: the nearest change before it.
        (int, bool) SideBefore(int offset)
        {
            for (var k = spans.Count - 1; k >= 0; k--)
                if (spans[k].End <= offset)
                    return (k, true);
            return (0, false);
        }

        var expected = new Dictionary<int, Token>();
        foreach (var token in tokens)
            if (Counts(token) && !changes.Any(change => token.Start < change.Span.End && token.End > change.Span.Start
                    || change.Span.Length == 0 && token.Start < change.Span.Start && token.End > change.Span.Start))
                expected[Moved(token.Start)] = token;

        // The tokens each change's new text lexes to in the edited text.
        var own = spans.Select(_ => new List<Token>()).ToList();
        foreach (var token in Lexer.Tokenize(TextChange.Apply(text, changes)).Tokens.Where(Counts))
        {
            var inside = false;
            for (var k = 0; k < spans.Count; k++)
            {
                var (start, end) = spans[k];
                if (token.Start < start && token.End > start) joined.Add((k, false));
                if (token.Start < end && token.End > end) joined.Add((k, true));
                if (token.Start >= start && token.End <= end && end > start)
                {
                    inside = true;
                    own[k].Add(token);
                }
            }
            if (inside)
                continue;
            if (expected.TryGetValue(token.Start, out var original) && original.Kind == token.Kind && original.Value == token.Value)
                expected.Remove(token.Start);
            else
                joined.Add(SideBefore(token.Start));
        }
        // An original token that is gone: the text before it took it in, as `/` takes a comment's `/*` into `//`.
        foreach (var gone in expected.Keys)
            joined.Add(SideBefore(gone));
        // A change's new text lexes in place to the tokens it lexes to alone: a `/` before a block comment that runs
        // over a line end turns into a line comment that ends at that line end, leaving every other token in place
        // and itself gone. No side was found then, so both get a space; a later round spaces both sides anyway.
        for (var k = 0; k < changes.Count; k++)
        {
            var alone = Lexer.Tokenize(changes[k].NewText).Tokens.Where(Counts).Select(t => (t.Kind, t.Value));
            if (!own[k].Select(t => (t.Kind, t.Value)).SequenceEqual(alone)
                && !joined.Contains((k, false)) && !joined.Contains((k, true)))
            {
                joined.Add((k, false));
                joined.Add((k, true));
            }
        }
        return joined;
    }

    // A run of line ends lexes as one token, so a removed statement can merge two; a line end is not compared.
    private static bool Counts(Token token) => token.Kind is not (TokenKind.Eof or TokenKind.Newline);

    /// <summary>The node <paramref name="node"/> was written as, or null when it is synthesized or not a node of
    /// <see cref="Source"/>'s tree.</summary>
    public SyntaxNode? Node(BoundNode node) =>
        !node.Synthesized && ReferenceEquals(node.Syntax.Tree, Source.Tree) ? node.Syntax : null;

    /// <summary>The node <paramref name="node"/> was written as, with the parentheses around it.</summary>
    public SyntaxNode? Written(BoundNode node)
    {
        var written = Node(node);
        while (written?.Parent is { Kind: SyntaxKind.ParenthesizedExpression or SyntaxKind.ParenthesizedPattern } parent
               && parent.ChildNodes().Count() == 1)
            written = parent;
        return written;
    }

    public string Text(SyntaxElement element) => Source.Text.Substring(element.Span.Start, element.Span.Length);

    public string Text(SourceSpan span) => Source.Text.Substring(span.Start, span.Length);

    /// <summary>Writes <paramref name="text"/> in place of <paramref name="node"/>.</summary>
    public IReadOnlyList<TextChange>? Replace(BoundNode node, string text) =>
        Node(node) is { } written ? [new TextChange(written.Span, text)] : null;

    /// <summary>Writes <paramref name="kept"/>, as written, in place of <paramref name="node"/>. The kept node binds
    /// at least as tightly as the node it replaces, so it needs no new parentheses.</summary>
    public IReadOnlyList<TextChange>? ReplaceWith(BoundNode node, BoundNode kept) =>
        Written(kept) is { } written ? Replace(node, Text(written)) : null;

    /// <summary>Writes <paramref name="name"/> for the last name of <paramref name="node"/>: the member of a member
    /// access, the last part of a dotted name, the name a call calls, or the last part of a construction's type.</summary>
    public IReadOnlyList<TextChange>? Rename(BoundNode node, string name) =>
        Node(node) is { } written && LastName(written) is { } token ? [SyntaxEdits.Replace(token, name)] : null;

    /// <summary>Writes <c>!</c> before <paramref name="condition"/>.</summary>
    public IReadOnlyList<TextChange>? Negate(BoundNode condition) =>
        Node(condition) is { } written ? [new TextChange(written.Span, "!" + Postfix(written))] : null;

    /// <summary>Removes the second argument of a call, from the end of <paramref name="kept"/> through the end of
    /// <paramref name="dropped"/>.</summary>
    public IReadOnlyList<TextChange>? ElideSecondArgument(BoundNode kept, BoundNode dropped) =>
        Written(kept) is { } first && Written(dropped) is { } second
            ? [new TextChange(new SourceSpan(first.Span.End, second.Span.End - first.Span.End), "")]
            : null;

    /// <summary>Replaces <paramref name="site"/> with its receiver, unwrapping <paramref name="aliasHops"/> aliases
    /// through <c>.Value</c>.</summary>
    public IReadOnlyList<TextChange>? ReplaceWithReceiver(BoundNode site, BoundExpr receiver, int aliasHops) =>
        ReceiverOf(site, receiver) is { } target
            ? Replace(site, WithValues(target, aliasHops))
            : null;

    /// <summary>Replaces <paramref name="site"/> with <paramref name="site"/> followed by <c>.Reverse</c>.</summary>
    public IReadOnlyList<TextChange>? ReverseResult(BoundNode site) =>
        Node(site) is { } written
            ? Replace(site, Postfix(written, member: true) + ".Reverse")
            : null;

    /// <summary>Appends <c>.Reverse</c> to the receiver of <paramref name="site"/>.</summary>
    public IReadOnlyList<TextChange>? ReverseReceiver(BoundNode site, BoundExpr receiver) =>
        ReceiverOf(site, receiver) is { } target
            ? [new TextChange(target.Span, Postfix(target, member: true) + ".Reverse")]
            : null;

    /// <summary>Replaces <paramref name="site"/> with <c>(receiver == other)</c>, unwrapping aliases on each side.</summary>
    public IReadOnlyList<TextChange>? ReplaceWithEquality(
        BoundNode site, BoundExpr receiver, int receiverHops, BoundExpr other, int otherHops) =>
        ReceiverOf(site, receiver) is { } left && Written(other) is { } right
            ? Replace(site, $"({WithValues(left, receiverHops, 3)} == {WithValues(new ReceiverTarget(right.Span, right, false), otherHops, 3)})")
            : null;

    /// <summary>Swaps the receiver of <paramref name="site"/> with <paramref name="argument"/>.</summary>
    public IReadOnlyList<TextChange>? SwapReceiverWithArgument(
        BoundNode site, BoundExpr receiver, BoundExpr argument, bool plainName)
    {
        if (ReceiverOf(site, receiver) is not { } a || Written(argument) is not { } b || a.Span.End > b.Span.Start)
            return null;
        return [new TextChange(a.Span, Receiver(b, plainName)), new TextChange(b.Span, Text(a.Span))];
    }

    private readonly struct ReceiverTarget
    {
        public ReceiverTarget(SourceSpan span, SyntaxNode? node, bool isDottedPrefix)
        {
            Span = span;
            Node = node;
            IsDottedPrefix = isDottedPrefix;
        }

        public SourceSpan Span { get; }
        public SyntaxNode? Node { get; }
        public bool IsDottedPrefix { get; }
    }

    private ReceiverTarget? ReceiverOf(BoundNode site, BoundExpr receiver)
    {
        if (Written(receiver) is { } written)
            return new ReceiverTarget(written.Span, written, isDottedPrefix: false);
        if (Node(site) is not { } siteNode)
            return null;
        var pathNode = siteNode.Kind == SyntaxKind.CallExpression
            ? new CallExpressionSyntax(siteNode).Target?.Node
            : siteNode;
        if (pathNode is not { Kind: SyntaxKind.QualifiedNameExpression })
            return null;
        var parts = new QualifiedNameExpressionSyntax(pathNode).PartTokens;
        if (parts.Count < 2)
            return null;
        var start = parts[0].Span.Start;
        var end = parts[parts.Count - 2].Span.End;
        return new ReceiverTarget(new SourceSpan(start, end - start), node: null, isDottedPrefix: true);
    }

    private string WithValues(ReceiverTarget target, int aliasHops, int precedence = 0)
    {
        if (aliasHops == 0)
            return target.Node is { } node && precedence != 0 ? Operand(node, precedence) : Text(target.Span);
        var text = Postfix(target, member: true);
        for (var i = 0; i < aliasHops; i++)
            text += ".Value";
        return text;
    }

    private string Postfix(ReceiverTarget target, bool member) =>
        target.Node is { } node
            ? Postfix(node, member)
            : target.IsDottedPrefix && member
                ? $"({Text(target.Span)})"
                : Text(target.Span);

    /// <summary>The text of <paramref name="node"/> where a prefix operator, or with <paramref name="member"/> a
    /// <c>.Member</c>, binds to it: in parentheses unless it binds as tightly as a call. A dotted name or a number takes
    /// a <c>.Member</c> into itself, so it needs them there too.</summary>
    public string Postfix(SyntaxNode node, bool member = false) =>
        node.Kind is SyntaxKind.NameExpression or SyntaxKind.MemberAccessExpression or SyntaxKind.CallExpression
            or SyntaxKind.IndexExpression or SyntaxKind.ParenthesizedExpression or SyntaxKind.ItExpression
            or SyntaxKind.ListExpression or SyntaxKind.SomeExpression
        || !member && node.Kind is SyntaxKind.QualifiedNameExpression or SyntaxKind.LiteralExpression
            ? Text(node)
            : $"({Text(node)})";

    /// <summary>The text of <paramref name="node"/> as an operand of an operator of <paramref name="precedence"/>: in
    /// parentheses when it is a bare operation that binds no more tightly.</summary>
    public string Operand(SyntaxNode node, int precedence) =>
        (node.Kind == SyntaxKind.BinaryExpression && new BinaryExpressionSyntax(node).Operator is { } op
            && Precedence(op) <= precedence)
        || (precedence > 0 && node.Kind is SyntaxKind.TernaryExpression or SyntaxKind.WithExpression or SyntaxKind.LambdaExpression)
            ? $"({Text(node)})"
            : Text(node);

    /// <summary>The edit that writes <paramref name="replacement"/> for the operator of <paramref name="comparison"/>
    /// in a table cell such as <c>&gt;= 100.00</c>.</summary>
    public IReadOnlyList<TextChange>? ComparisonOperator(BoundComparisonPattern comparison, string replacement) =>
        Node(comparison) is { Kind: SyntaxKind.ComparisonPattern } pattern
        && new ComparisonPatternSyntax(pattern).OperatorToken is { } compared
        && compared.Text == comparison.Operator && replacement is "<" or "<=" or ">" or ">="
            ? [SyntaxEdits.Replace(compared, replacement)]
            : null;

    /// <summary>The edit that writes <paramref name="replacement"/> for the operator of <paramref name="binary"/>,
    /// or null when the operator is not a token of the text, as in a literal pattern the parser lowers to `==`. When
    /// the new operator binds more or less tightly than the old one, the edit adds the parentheses that keep the
    /// operands and the operation where they were.</summary>
    public IReadOnlyList<TextChange>? BinaryOperator(BoundBinary binary, string replacement)
    {
        if (Node(binary) is not { Kind: SyntaxKind.BinaryExpression } node
            || new BinaryExpressionSyntax(node).OperatorToken is not { } token
            || token.Text != binary.Operator)
            return null;
        var changes = new List<TextChange> { SyntaxEdits.Replace(token, replacement) };
        var before = Precedence(binary.Operator);
        var after = Precedence(replacement);
        if (before == after)
            return changes;

        var operands = node.ChildNodes().Where(child => SyntaxViews.IsValue(child.Kind)).ToList();
        if (operands.Count != 2)
            return null;
        if (Regroups(operands[0], after, right: false))
            Parenthesize(operands[0]);
        if (Regroups(operands[1], after, right: true))
            Parenthesize(operands[1]);
        if (node.Parent?.Kind is SyntaxKind.BinaryExpression or SyntaxKind.RoundedExpression)
            Parenthesize(node);
        return changes;

        void Parenthesize(SyntaxNode wrapped)
        {
            changes.Add(TextChange.Insert(wrapped.Span.Start, "("));
            changes.Add(TextChange.Insert(wrapped.Span.End, ")"));
        }
    }

    /// <summary>The edit that writes <paramref name="mode"/> for the rounding mode of <paramref name="rounded"/>.</summary>
    public IReadOnlyList<TextChange>? RoundingMode(BoundRounded rounded, string mode) =>
        Node(rounded) is { Kind: SyntaxKind.RoundedExpression } node
        && new RoundedExpressionSyntax(node).RoundingModeToken is { } token
        && token.Text == rounded.Mode
            ? [SyntaxEdits.Replace(token, mode)]
            : null;

    /// <summary>The edit that writes <paramref name="places"/> for the places after <c>to</c> of
    /// <paramref name="rounded"/>.</summary>
    public IReadOnlyList<TextChange>? RoundingPlaces(BoundRounded rounded, long places) =>
        Node(rounded) is { Kind: SyntaxKind.RoundedExpression } node
        && node.ChildToken(TokenKind.To) is { } to && to.NextToken() is { Kind: TokenKind.IntegerLiteral } token
            ? [SyntaxEdits.Replace(token, places.ToString(CultureInfo.InvariantCulture))]
            : null;

    /// <summary>The edit that removes the statement <paramref name="statement"/>. The body of an <c>else if</c> is
    /// the inner <c>if</c> alone under an <c>else</c> clause, so removing that leaves <c>else { }</c>.</summary>
    public IReadOnlyList<TextChange>? Remove(BoundStmt statement) =>
        Node(statement) is { } written
            ? [new TextChange(written.Span, written.Parent?.Kind == SyntaxKind.ElseClause ? "{ }" : "")]
            : null;

    /// <summary>The edit that removes the guard clause of <paramref name="arm"/> with the space before it.</summary>
    public IReadOnlyList<TextChange>? RemoveGuard(BoundNode arm) =>
        Node(arm)?.ChildNode(SyntaxKind.GuardClause) is { } guard
        && guard.FirstToken()?.PreviousToken() is { } before
            ? [new TextChange(new SourceSpan(before.Span.End, guard.Span.End - before.Span.End), "")]
            : null;

    /// <summary>The edit that writes <paramref name="first"/> and <paramref name="second"/>, as written, each in the
    /// other's place. With <paramref name="firstIsReceiver"/>, the second goes to the place of the receiver of a member
    /// access (<see cref="Receiver"/>); <paramref name="plainName"/> says it is the name of a parameter or local.</summary>
    public IReadOnlyList<TextChange>? Swap(BoundNode first, BoundNode second, bool firstIsReceiver = false, bool plainName = false)
    {
        if (Written(first) is not { } a || Written(second) is not { } b)
            return null;
        if (!firstIsReceiver && b.Span.End <= a.Span.Start)
            (a, b) = (b, a);
        if (a.Span.End > b.Span.Start) return null;
        return [new TextChange(a.Span, firstIsReceiver ? Receiver(b, plainName) : Text(b)), new TextChange(b.Span, Text(a))];
    }

    /// <summary>The edit that moves the first of <paramref name="nodes"/> after the last. Each node writes over the
    /// place of the one before it, so the separators and comments between them stay.</summary>
    public IReadOnlyList<TextChange>? MoveFirstToLast(IReadOnlyList<BoundNode> nodes)
    {
        var written = nodes.Select(Node).ToArray();
        if (written.Any(node => node is null)) return null;
        return [.. written.Select((node, index) => new TextChange(node!.Span, Text(written[(index + 1) % written.Length]!)))];
    }

    /// <summary>The edit that removes <paramref name="update"/> from the braces that list it with the updates
    /// <paramref name="all"/>, with the comma that separates it from the next or the previous one.</summary>
    public IReadOnlyList<TextChange>? RemoveListed(BoundNode update, IReadOnlyList<BoundNode> all)
    {
        var index = all.TakeWhile(other => !ReferenceEquals(other, update)).Count();
        if (Node(update) is not { } written || all.Count < 2) return null;
        if (index + 1 < all.Count)
            return Node(all[index + 1]) is { } next
                ? [new TextChange(new SourceSpan(written.Span.Start, next.Span.Start - written.Span.Start), "")]
                : null;
        return Node(all[index - 1]) is { } previous
            ? [new TextChange(new SourceSpan(previous.Span.End, written.Span.End - previous.Span.End), "")]
            : null;
    }

    /// <summary>The edit that removes the only update of <paramref name="arrow"/>. An arrow that names no target then
    /// keeps the state, and a clause list that would be empty keeps a <c>fulfills</c> clause, which does nothing.</summary>
    public IReadOnlyList<TextChange>? RemoveUpdates(BoundTransitionArrow arrow, bool onlyClause)
    {
        if (Node(arrow) is not { } written || written.ChildNode(SyntaxKind.ArrowWithClause) is not { } with) return null;
        var text = new TransitionArrowSyntax(written).TargetOmitted ? "unchanged" : onlyClause ? "fulfills(\"\")" : "";
        return [new TextChange(with.Span, text)];
    }

    /// <summary>The text of <paramref name="node"/> moved to the place of a receiver, before a <c>.Member</c>: in
    /// parentheses unless it is a member access, a call, an index or already in parentheses, or, with
    /// <paramref name="plainName"/>, the name of a parameter or local. Any other name may read as the head of a
    /// dotted name there: <c>Ready.Choose(a)</c> calls <c>Choose</c> of <c>Ready</c>, where <c>(Ready).Choose(a)</c>
    /// calls it on the case. A dotted name, a number, a unary or a binary operation would take the member into
    /// itself.</summary>
    public string Receiver(SyntaxNode node, bool plainName) =>
        node.Kind is SyntaxKind.MemberAccessExpression or SyntaxKind.CallExpression or SyntaxKind.IndexExpression
            or SyntaxKind.ParenthesizedExpression
        || plainName && node.Kind == SyntaxKind.NameExpression
            ? Text(node)
            : $"({Text(node)})";

    private static SyntaxToken? LastName(SyntaxNode node) => node.Kind switch
    {
        SyntaxKind.NameExpression => new NameExpressionSyntax(node).NameToken,
        SyntaxKind.QualifiedNameExpression => new QualifiedNameExpressionSyntax(node).PartTokens is { Count: > 0 } parts ? parts[parts.Count - 1] : null,
        SyntaxKind.MemberAccessExpression => new MemberAccessExpressionSyntax(node).MemberToken,
        SyntaxKind.CallExpression => new CallExpressionSyntax(node).Target is { } target ? LastName(target.Node) : null,
        SyntaxKind.ConstructExpression => node.ChildNode(SyntaxKind.TypeReference) is { } type
            ? type.Children.TakeWhile(c => c is not SyntaxNode { Kind: SyntaxKind.TypeArgumentList })
                .SelectMany(c => c is SyntaxNode n ? n.DescendantTokens() : [(SyntaxToken)c])
                .LastOrDefault(t => t.Kind != TokenKind.Dot)
            : null,
        _ => null,
    };

    // An operand regroups under the new operator when it is a bare operation that binds no more tightly: on the
    // left the parser groups equal operators to the left, so only a looser one regroups there.
    private static bool Regroups(SyntaxNode operand, int precedence, bool right) =>
        operand.Kind == SyntaxKind.BinaryExpression
        && new BinaryExpressionSyntax(operand).Operator is { } op
        && (right ? Precedence(op) <= precedence : Precedence(op) < precedence);

    /// <summary>How tightly the parser binds a binary operator: a higher number binds more tightly.</summary>
    internal static int Precedence(string op) => op switch
    {
        "||" => 1,
        "&&" => 2,
        "==" or "!=" => 3,
        "<" or "<=" or ">" or ">=" => 4,
        "+" or "-" => 5,
        "*" or "/" => 6,
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, "not a binary operator"),
    };
}
