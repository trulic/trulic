using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary><c>transitions on Field { … }</c> in a shape or an entity, or <c>transitions { … }</c> in a
/// union or over the whole record. The Ast record is <see cref="TransitionsBlock"/>; its fields that a
/// later pass sets (<see cref="TransitionsBlock.Decorated"/>, the lent error union) have no syntax.</summary>
public sealed class TransitionsBlockSyntax : SyntaxView
{
    private IReadOnlyList<string>? _capabilities;
    private IReadOnlyList<TransitionSyntax>? _entries;
    private NeverClaimSyntax[]? _never;
    private IReadOnlyList<VerifyBlockSyntax>? _verifyBlocks;
    private IReadOnlyList<ForallBlockSyntax>? _forallBlocks;
    private IReadOnlyList<FieldAssignmentSyntax>? _initRecord;
    private IReadOnlyList<FactGroupSyntax>? _handles;

    internal TransitionsBlockSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The state field after <c>on</c>, or null.</summary>
    public string? TargetField => Token(TokenKind.On) is null ? null : Token(TokenKind.TypeIdentifier)?.Value;

    public IReadOnlyList<string> Capabilities => _capabilities ??= FunctionDeclarationSyntax.UsingCapabilities(Child(SyntaxKind.UsingClause));

    public SourceLocation? CapabilitiesClauseLocation => Child(SyntaxKind.UsingClause)?.Location;

    public IReadOnlyList<TransitionSyntax> Entries => _entries ??= Children<TransitionSyntax>(SyntaxKind.Transition);

    /// <summary>The <c>never</c> claims, also those of a retired <c>forbidden { … }</c> block.</summary>
    public IReadOnlyList<NeverClaimSyntax> Never =>
        _never ??= [.. Node.ChildNodes().SelectMany(n => n.Kind == SyntaxKind.NeverBlock ? n.ChildNodes(SyntaxKind.NeverClaim) : n.Kind == SyntaxKind.NeverClaim ? [n] : [])
            .Select(n => (NeverClaimSyntax)Of(n)!)];

    public IReadOnlyList<VerifyBlockSyntax> VerifyBlocks => _verifyBlocks ??= Children<VerifyBlockSyntax>(SyntaxKind.VerifyBlock);

    public IReadOnlyList<ForallBlockSyntax> ForallBlocks => _forallBlocks ??= Children<ForallBlockSyntax>(SyntaxKind.VerifyForallBlock);

    /// <summary>The state after <c>init</c>, or null.</summary>
    public string? InitState => Child(SyntaxKind.InitState)?.ChildToken(TokenKind.TypeIdentifier)?.Value;

    /// <summary>Where the <c>init</c> keyword starts, or null without an <c>init</c> clause.</summary>
    public SourceLocation? InitLocation => (Child(SyntaxKind.InitState) ?? Child(SyntaxKind.InitRecord))?.Location;

    /// <summary>The fields of <c>init { … }</c>, or null.</summary>
    public IReadOnlyList<FieldAssignmentSyntax>? InitRecord =>
        _initRecord ??= Child(SyntaxKind.InitRecord) is { } init ? ChildrenOf<FieldAssignmentSyntax>(init, SyntaxKind.FieldAssignment) : null;

    public string? StartState => StartStateOf(null);

    internal SyntaxView? SeedValue() =>
        TargetField is { } governed
            ? InitRecord?.FirstOrDefault(a => a.Path.Count == 1 && string.Equals(a.Path[0], governed, StringComparison.Ordinal))?.Value
            : null;

    public string? StartStateOf(Func<SyntaxView, string?>? entered) =>
        InitState ?? (SeedValue() is { } value ? entered?.Invoke(value) ?? SpelledCase(value) : null);

    internal static string? SpelledCase(SyntaxView value) => value switch
    {
        NameExpressionSyntax { Name: { } name } => name,
        QualifiedNameExpressionSyntax { Parts.Count: > 0 } qualified => qualified.Parts[qualified.Parts.Count - 1],
        CallExpressionSyntax { Target: var callee and (NameExpressionSyntax or QualifiedNameExpressionSyntax) } => SpelledCase(callee),
        ConstructExpressionSyntax { Type.Name: { } name } => name.Substring(name.LastIndexOf('.') + 1),
        _ => null,
    };

    public IReadOnlyList<FactGroupSyntax> Handles => _handles ??= Children<FactGroupSyntax>(SyntaxKind.FactGroup);

    /// <summary>Whether the block governs the whole record: no <c>on</c>, in a shape or an entity.</summary>
    public bool WholeRecord => TargetField is null && Node.Parent?.Kind != SyntaxKind.UnionDeclaration;

    public TransitionSyntax? EntryNamed(string name)
    {
        TransitionSyntax? found = null;
        foreach (var entry in Entries)
        {
            if (!string.Equals(entry.Name, name, StringComparison.Ordinal))
                continue;
            if (found is not null)
                return null;
            found = entry;
        }
        return found;
    }

    public TransitionSyntax? EntryCalledBy(CallExpressionSyntax call)
    {
        if (call.Target is not NameExpressionSyntax { Name: { } targetName })
            return null;
        var named = new List<TransitionSyntax>();
        foreach (var entry in Entries)
            if (string.Equals(entry.Name, targetName, StringComparison.Ordinal))
                named.Add(entry);
        if (named.Count <= 1)
            return named.Count == 1 ? named[0] : null;

        var positional = 0;
        foreach (var argument in call.Arguments)
            if (argument is not FieldAssignmentSyntax)
                positional++;
        static int Least(TransitionSyntax entry) => (entry.IsCreation ? 0 : 1) + entry.Params.Count;
        var exact = named.FindAll(entry => Least(entry) == positional);
        if (exact.Count > 0)
            return exact.Count == 1 ? exact[0] : null;
        var withCapabilities = named.FindAll(entry =>
            positional > Least(entry) && positional <= Least(entry) + Capabilities.Count);
        return withCapabilities.Count == 1 ? withCapabilities[0] : null;
    }
}

/// <summary><c>Name(params): From =&gt; To</c> or <c>Name { arrows }</c>. The Ast record is
/// <see cref="TransitionEntry"/>.</summary>
public sealed class TransitionSyntax : SyntaxView
{
    private IReadOnlyList<ParameterSyntax>? _params;
    private IReadOnlyList<TransitionArrowSyntax>? _arrows;

    internal TransitionSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => Token(TokenKind.TypeIdentifier);

    public string? Name => NameToken?.Value;

    public IReadOnlyList<ParameterSyntax> Params => _params ??= FunctionDeclarationSyntax.Parameters(Node);

    public bool EmptyParens => Child(SyntaxKind.ParameterList) is { } list && list.ChildNode(SyntaxKind.Parameter) is null;

    public IReadOnlyList<TransitionArrowSyntax> Arrows => _arrows ??= Children<TransitionArrowSyntax>(SyntaxKind.TransitionArrow);

    /// <summary>Whether every arrow of the transition starts from <c>init</c>.</summary>
    public bool IsCreation => Arrows.Count > 0 && Arrows.All(a => a.FromInit);

    /// <summary>The clauses of a clauses-only transition, or null.</summary>
    public TransitionArrowSyntax? Clauses => Child<TransitionArrowSyntax>(SyntaxKind.TransitionClauses);

    /// <summary>The reason after <c>because</c>, or null.</summary>
    public string? StatedRationale => FunctionDeclarationSyntax.BecauseText(Child(SyntaxKind.BecauseClause));

    /// <summary>The error after <c>otherwise rejects</c>, or null.</summary>
    public SyntaxView? OtherwiseRejects => Child(SyntaxKind.OtherwiseClause) is { } clause ? ValueAt(clause, 0) : null;

    public SourceLocation? OtherwiseLocation => Child(SyntaxKind.OtherwiseClause)?.Location;

    public SourceLocation? OpeningBraceLocation => Token(TokenKind.LBrace)?.Location;

    public DocCommentSyntax? Doc => Child<DocCommentSyntax>(SyntaxKind.DocComment);
}

/// <summary><c>Head: From =&gt; To</c> or <c>Head { arrows }</c> in a fact group. The Ast record is
/// <see cref="TransitionEntry"/>; its <see cref="TransitionEntry.Name"/> is the state that
/// <see cref="HeadPattern"/> names.</summary>
public sealed class FactSyntax : SyntaxView
{
    private IReadOnlyList<TransitionArrowSyntax>? _arrows;

    internal FactSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The state that <see cref="HeadPattern"/> names, matching <see cref="TransitionEntry.Name"/>.</summary>
    public string? Name => TransitionArrowSyntax.StateNameOf(HeadPattern);

    /// <summary>The head pattern as written, such as <c>Captured</c> or <c>Captured c</c>.</summary>
    public SyntaxView? HeadPattern => ValueAt(0);

    /// <summary>The binder of a head such as <c>Captured c</c>, or null.</summary>
    public string? Binding => HeadPattern is BoundCasePatternSyntax bound ? bound.Name : null;

    public IReadOnlyList<TransitionArrowSyntax> Arrows => _arrows ??= Children<TransitionArrowSyntax>(SyntaxKind.TransitionArrow);

    public SourceLocation? OpeningBraceLocation => Token(TokenKind.LBrace)?.Location;

    public DocCommentSyntax? Doc => Child<DocCommentSyntax>(SyntaxKind.DocComment);
}

/// <summary><c>Head { facts }</c> in a transitions block. The Ast record is <see cref="HandlesGroup"/>.</summary>
public sealed class FactGroupSyntax : SyntaxView
{
    private IReadOnlyList<FactSyntax>? _facts;

    internal FactGroupSyntax(SyntaxNode node) : base(node) { }

    public TypeReferenceSyntax? Union => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public IReadOnlyList<FactSyntax> Facts => _facts ??= Children<FactSyntax>(SyntaxKind.Fact);
}

/// <summary><c>From =&gt; To when guard</c> with its checks, updates and references, or the clauses of a
/// clauses-only transition. The Ast record is <see cref="TransitionArrow"/>. The view gives the sources as
/// written patterns; the Ast's <see cref="TransitionArrow.SourceVariants"/> are the states they name, and
/// its <see cref="TransitionArrow.SourcePatterns"/> are kept only when a source binds.</summary>
public sealed class TransitionArrowSyntax : SyntaxView
{
    private IReadOnlyList<SyntaxView>? _sources;
    private IReadOnlyList<string>? _sourceVariants;
    private IReadOnlyList<CheckClauseSyntax>? _checks;
    private IReadOnlyList<FieldAssignmentSyntax>? _withUpdates;
    private IReadOnlyList<string>? _fulfills;

    internal TransitionArrowSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The source patterns before <c>=&gt;</c>, without <c>init</c> and <c>_</c>.</summary>
    public IReadOnlyList<SyntaxView> Sources =>
        _sources ??= Child(SyntaxKind.TransitionSourceList) is { } list
            ? ListItems(list)
            : [.. BeforeArrow.Where(n => SyntaxViews.IsValue(n.Kind)).Select(Unwrapped).OfType<SyntaxView>()];

    /// <summary>The state names of <see cref="Sources"/>, matching <see cref="TransitionArrow.SourceVariants"/>.</summary>
    public IReadOnlyList<string> SourceVariants
    {
        get
        {
            if (_sourceVariants is not null)
                return _sourceVariants;
            var sources = Sources;
            if (sources.Count == 0)
                return _sourceVariants = [];
            List<string>? names = null;
            for (var i = 0; i < sources.Count; i++)
            {
                if (StateNameOf(sources[i]) is { } name)
                {
                    names ??= [];
                    names.Add(name);
                }
            }
            return _sourceVariants = names is null ? [] : names;
        }
    }

    public bool FromInit =>
        BeforeArrow.Any(n => n.Kind == SyntaxKind.InitState)
        || Child(SyntaxKind.TransitionSourceList)?.ChildNode(SyntaxKind.InitState) is not null;

    public bool FromAny => Node.FirstToken()?.Kind == TokenKind.Underscore;

    /// <summary>The target after <c>=&gt;</c>, or null for <c>unchanged</c> or an omitted target.</summary>
    public SyntaxView? TargetVariant => ValueAfter(TokenKind.Arrow);

    public bool IsUnchanged => TargetVariant is null;

    /// <summary>Whether <c>with { … }</c> follows <c>=&gt;</c> directly.</summary>
    public bool TargetOmitted =>
        Node.Children.SkipWhile(c => c is not SyntaxToken { Kind: TokenKind.Arrow }).Skip(1).FirstOrDefault() is SyntaxNode { Kind: SyntaxKind.ArrowWithClause };

    public SyntaxView? Guard => Child(SyntaxKind.GuardClause) is { } clause ? ValueAt(clause, 0) : null;

    public IReadOnlyList<CheckClauseSyntax> Checks => _checks ??= Children<CheckClauseSyntax>(SyntaxKind.CheckClause);

    public IReadOnlyList<FieldAssignmentSyntax> WithUpdates =>
        _withUpdates ??= With is { } with ? ChildrenOf<FieldAssignmentSyntax>(with, SyntaxKind.FieldAssignment) : [];

    public bool WithTrailingComma => With is { } with && TrailingCommaBefore(with, TokenKind.RBrace);

    public bool EmptyWith => With is { } with && with.ChildNode(SyntaxKind.FieldAssignment) is null;

    public IReadOnlyList<string> Fulfills => _fulfills ??= FunctionDeclarationSyntax.FulfillsReferences(Child(SyntaxKind.FulfillsClause));

    /// <summary>The reason after <c>because</c>, or null.</summary>
    public string? StatedRationale => FunctionDeclarationSyntax.BecauseText(Child(SyntaxKind.BecauseClause));

    internal static string? StateNameOf(SyntaxView? pattern) => pattern switch
    {
        BoundCasePatternSyntax bound => bound.Case is WildcardPatternSyntax ? null : StateNameOf(bound.Case),
        NamePatternSyntax { Name: { } name } => UppercaseName(name),
        NameExpressionSyntax { Name: { } name } => UppercaseName(name),
        CasePatternSyntax { Parts: { Count: > 0 } parts } => parts.Count == 1 ? UppercaseName(parts[0]) : parts[parts.Count - 1],
        QualifiedNameExpressionSyntax { Parts: { Count: > 0 } parts } => parts[parts.Count - 1],
        TypeCasePatternSyntax { Type: { } type } => type.UnqualifiedName(),
        CasePayloadPatternSyntax
        {
            Target: NameExpressionSyntax or QualifiedNameExpressionSyntax
                or CasePatternSyntax or TypeCasePatternSyntax,
        } payload => StateNameOf(payload.Target),
        CallExpressionSyntax { Target: NameExpressionSyntax or QualifiedNameExpressionSyntax } call => StateNameOf(call.Target),
        RecordPatternSyntax { Type: { } type } => type.UnqualifiedName(),
        ConstructExpressionSyntax { Type: { } type } => type.UnqualifiedName(),
        ParenthesizedPatternSyntax parenthesized => StateNameOf(parenthesized.Pattern),
        _ => null,
    };

    private static string? UppercaseName(string name) => name.Length > 0 && char.IsUpper(name[0]) ? name : null;

    private SyntaxNode? With => Child(SyntaxKind.ArrowWithClause);

    private IEnumerable<SyntaxNode> BeforeArrow =>
        Node.Children.TakeWhile(c => c is not SyntaxToken { Kind: TokenKind.Arrow }).OfType<SyntaxNode>();
}

/// <summary><c>never From =&gt; To because "reason"</c>. The Ast record is
/// <see cref="NeverTransitionEntry"/>; for the last claim of a retired <c>forbidden { … }</c> block, the
/// Ast ends the claim at the <c>}</c> of the block.</summary>
public sealed class NeverClaimSyntax : SyntaxView
{
    private string[]? _sourceVariants;

    internal NeverClaimSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The source states before <c>=&gt;</c>, without <c>init</c>.</summary>
    public IReadOnlyList<string> SourceVariants =>
        _sourceVariants ??= [.. SourceTokens.Where(t => t.Kind == TokenKind.TypeIdentifier).Select(t => t.Value)];

    public bool FromInit =>
        Child(SyntaxKind.InitState) is not null || Child(SyntaxKind.TransitionSourceList)?.ChildNode(SyntaxKind.InitState) is not null;

    public string? TargetVariant =>
        Node.ChildTokens().SkipWhile(t => t.Kind != TokenKind.Arrow).Skip(1).FirstOrDefault(t => t.Kind == TokenKind.TypeIdentifier)?.Value;

    public string? Because => Token(TokenKind.Because) is null ? null : Token(TokenKind.StringLiteral)?.Value;

    /// <summary>Where the <c>never</c> or retired <c>forbidden</c> keyword starts.</summary>
    public SourceLocation HeaderLocation =>
        Node.Parent is { Kind: SyntaxKind.NeverBlock } block ? block.Location : Location;

    /// <summary>Whether the claim is <c>never ever</c>.</summary>
    public bool Ever => Node.ChildTokens().Skip(1).FirstOrDefault() is { Kind: TokenKind.Identifier, Text: "ever" };

    /// <summary>Whether the claim is spelled with the retired keyword <c>forbidden</c>, alone or in a
    /// block.</summary>
    public bool RetiredKeyword =>
        Node.Parent?.Kind == SyntaxKind.NeverBlock || Node.FirstToken() is { Kind: TokenKind.Identifier };

    private IEnumerable<SyntaxToken> SourceTokens
    {
        get
        {
            var before = Node.Children.TakeWhile(c => c is not SyntaxToken { Kind: TokenKind.Arrow }).ToList();
            var tokens = before.OfType<SyntaxToken>();
            return before.OfType<SyntaxNode>().FirstOrDefault(n => n.Kind == SyntaxKind.TransitionSourceList) is { } list
                ? tokens.Concat(list.ChildTokens())
                : tokens;
        }
    }
}
