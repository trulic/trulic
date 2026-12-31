using Trulic.Compiler.Syntax.Parsing;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary>The module: its header, imports, rationale and declarations.</summary>
public sealed class ModuleSyntax : SyntaxView
{
    private string[]? _implPaths;
    private IReadOnlyList<ImportSyntax>? _imports;
    private IReadOnlyList<DeclarationSyntax>? _declarations;
    private Dictionary<string, List<DeclarationSyntax>>? _types;
    private int _transitionBlocks = -1;
    private string? _name;

    internal ModuleSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The module of <paramref name="tree"/>, or null when the tree has none.</summary>
    public static ModuleSyntax? Of(SyntaxTree tree) => Of(tree.Root.ChildNode(SyntaxKind.Module)) as ModuleSyntax;

    public string? Name => _name ??= Dotted(Header?.ChildNode(SyntaxKind.QualifiedName));

    public bool IsExtern => Header?.ChildToken(TokenKind.Extern) is not null;

    /// <summary>The host files after <c>impl</c> in an extern module's header.</summary>
    public IReadOnlyList<string> ImplPaths =>
        _implPaths ??= Header?.ChildNode(SyntaxKind.ImplClause) is { } clause
            ? [.. clause.ChildTokens(TokenKind.StringLiteral).Select(t => t.Value)]
            : [];

    public IReadOnlyList<ImportSyntax> Imports => _imports ??= Children<ImportSyntax>(SyntaxKind.Import);

    public IReadOnlyList<DeclarationSyntax> Declarations
    {
        get
        {
            if (_declarations is not null)
                return _declarations;
            var children = Node.ChildrenArray;
            List<DeclarationSyntax>? decls = null;
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i] is SyntaxNode child && Of(child) is DeclarationSyntax decl)
                {
                    decls ??= [];
                    decls.Add(decl);
                }
            }
            return _declarations = decls is null ? [] : decls;
        }
    }

    public RationaleSyntax? Rationale => Child<RationaleSyntax>(SyntaxKind.Rationale);

    /// <summary>Whether a declaration of the module has a <c>transitions</c> block.</summary>
    internal bool DeclaresTransitions
    {
        get
        {
            if (_transitionBlocks < 0)
            {
                var count = 0;
                var decls = Declarations;
                for (var i = 0; i < decls.Count; i++)
                {
                    if (decls[i] is RecordDeclarationSyntax { Transitions: not null } or UnionDeclarationSyntax { Transitions: not null })
                        count++;
                }
                _transitionBlocks = count;
            }
            return _transitionBlocks > 0;
        }
    }

    /// <summary>The declarations of a type or a tag named <paramref name="name"/>, in declaration order.</summary>
    internal IReadOnlyList<DeclarationSyntax> TypesNamed(string name)
    {
        var types = System.Threading.Volatile.Read(ref _types);
        if (types is null)
        {
            types = new Dictionary<string, List<DeclarationSyntax>>(StringComparer.Ordinal);
            var declarations = Declarations;
            for (var i = 0; i < declarations.Count; i++)
            {
                if (declarations[i] is not (RecordDeclarationSyntax or UnionDeclarationSyntax or EnumDeclarationSyntax
                        or ErrorDeclarationSyntax or TraitDeclarationSyntax or TypeAliasDeclarationSyntax or TagDeclarationSyntax)
                    || declarations[i].Name is not { } declared)
                    continue;
                if (!types.TryGetValue(declared, out var named))
                    types[declared] = named = new List<DeclarationSyntax>(1);
                named.Add(declarations[i]);
            }
            types = System.Threading.Interlocked.CompareExchange(ref _types, types, null) ?? types;
        }
        return types.TryGetValue(name, out var found) ? found : Array.Empty<DeclarationSyntax>();
    }

    private SyntaxNode? Header => Child(SyntaxKind.ModuleHeader);
}

/// <summary><c>import Path as Alias { Types }</c>.</summary>
public sealed class ImportSyntax : SyntaxView
{
    private string[]? _typeList;
    private string? _modulePath;

    internal ImportSyntax(SyntaxNode node) : base(node) { }

    public string? ModulePath => _modulePath ??= Dotted(Child(SyntaxKind.QualifiedName));

    public string? Alias => Token(TokenKind.As) is null ? null : Token(TokenKind.TypeIdentifier)?.Value;

    public IReadOnlyList<string> TypeList =>
        _typeList ??= Child(SyntaxKind.ImportList) is { } list ? [.. list.ChildTokens(TokenKind.TypeIdentifier).Select(t => t.Value)] : [];
}

/// <summary><c>rationale { … }</c>.</summary>
public sealed class RationaleSyntax : SyntaxView
{
    internal RationaleSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The text with its common indent and its outer white space removed.</summary>
    public string Text => Parser.NormalizeRationale(Token(TokenKind.RationaleText)?.Value ?? "");
}

/// <summary>The <c>///</c> lines before a construct.</summary>
public sealed class DocCommentSyntax : SyntaxView
{
    internal DocCommentSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The text of each line, joined with line breaks.</summary>
    public string Text => string.Join("\n", Node.ChildTokens(TokenKind.DocComment).Select(t => t.Value));
}

/// <summary><c>type Name: Base</c> with its checks and verify blocks.</summary>
public sealed class TypeAliasDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<CheckClauseSyntax>? _checks;
    private IReadOnlyList<VerifyBlockSyntax>? _verifyBlocks;

    internal TypeAliasDeclarationSyntax(SyntaxNode node) : base(node) { }

    public TypeReferenceSyntax? BaseType => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public IReadOnlyList<CheckClauseSyntax> Checks => _checks ??= Children<CheckClauseSyntax>(SyntaxKind.CheckClause);

    public IReadOnlyList<VerifyBlockSyntax> VerifyBlocks => _verifyBlocks ??= Children<VerifyBlockSyntax>(SyntaxKind.VerifyBlock);
}

/// <summary>A shape or an entity: a record with fields, checks, examples and transitions.</summary>
public abstract class RecordDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<string>? _typeParams;
    private IReadOnlyList<TypeReferenceSyntax>? _traitImpls;
    private IReadOnlyList<FieldDeclarationSyntax>? _fields;
    private IReadOnlyList<CheckClauseSyntax>? _checks;
    private IReadOnlyList<ExampleBlockSyntax>? _examples;
    private IReadOnlyList<ImplementBlockSyntax>? _implementBlocks;

    private protected RecordDeclarationSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<string> TypeParams => _typeParams ??= TypeParameters(Node);

    public IReadOnlyList<TypeReferenceSyntax> TraitImpls =>
        _traitImpls ??= Child(SyntaxKind.TraitList) is { } list ? ChildrenOf<TypeReferenceSyntax>(list, SyntaxKind.TypeReference) : [];

    public IReadOnlyList<FieldDeclarationSyntax> Fields => _fields ??= Children<FieldDeclarationSyntax>(SyntaxKind.FieldDeclaration);

    public IReadOnlyList<CheckClauseSyntax> Checks => _checks ??= Children<CheckClauseSyntax>(SyntaxKind.CheckClause);

    public TransitionsBlockSyntax? Transitions => Child<TransitionsBlockSyntax>(SyntaxKind.TransitionsBlock);

    public IReadOnlyList<ExampleBlockSyntax> Examples => _examples ??= Children<ExampleBlockSyntax>(SyntaxKind.ExampleBlock);

    public IReadOnlyList<ImplementBlockSyntax> ImplementBlocks => _implementBlocks ??= Children<ImplementBlockSyntax>(SyntaxKind.ImplementBlock);

    internal static IReadOnlyList<string> TypeParameters(SyntaxNode node) =>
        node.ChildNode(SyntaxKind.TypeParameterList) is { } list
            ? [.. list.ChildTokens(TokenKind.TypeIdentifier).Select(t => t.Value)]
            : [];
}

/// <summary><c>shape Name { … }</c>.</summary>
public sealed class ShapeDeclarationSyntax : RecordDeclarationSyntax
{
    internal ShapeDeclarationSyntax(SyntaxNode node) : base(node) { }
}

/// <summary><c>entity Name(Id) { … }</c>.</summary>
public sealed class EntityDeclarationSyntax : RecordDeclarationSyntax
{
    internal EntityDeclarationSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The fields of the identity clause, or null without one.</summary>
    public IReadOnlyList<string>? ExplicitIdentityFields =>
        Child(SyntaxKind.IdentityClause) is { } clause ? [.. clause.ChildTokens(TokenKind.TypeIdentifier).Select(t => t.Value)] : null;
}

/// <summary><c>union Name { variants }</c> or <c>union Name(Types)</c>.</summary>
public sealed class UnionDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<string>? _typeParams;
    private IReadOnlyList<UnionVariantSyntax>? _variants;
    private IReadOnlyList<TypeReferenceSyntax>? _typeCases;

    internal UnionDeclarationSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<string> TypeParams => _typeParams ??= RecordDeclarationSyntax.TypeParameters(Node);

    public IReadOnlyList<UnionVariantSyntax> Variants => _variants ??= Children<UnionVariantSyntax>(SyntaxKind.UnionVariant);

    public IReadOnlyList<TypeReferenceSyntax> TypeCases =>
        _typeCases ??= Child(SyntaxKind.UnionTypeCases) is { } list ? ChildrenOf<TypeReferenceSyntax>(list, SyntaxKind.TypeReference) : [];

    public TransitionsBlockSyntax? Transitions => Child<TransitionsBlockSyntax>(SyntaxKind.TransitionsBlock);
}

/// <summary>A variant <c>Name(Fields)</c> of a union or an error.</summary>
public sealed class UnionVariantSyntax : SyntaxView
{
    private IReadOnlyList<FieldDeclarationSyntax>? _fields;

    internal UnionVariantSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => Token(TokenKind.TypeIdentifier);

    public string? Name => NameToken?.Value;

    public IReadOnlyList<FieldDeclarationSyntax> Fields =>
        _fields ??= Child(SyntaxKind.VariantFieldList) is { } list ? ChildrenOf<FieldDeclarationSyntax>(list, SyntaxKind.FieldDeclaration) : [];

    public DocCommentSyntax? Doc => Child<DocCommentSyntax>(SyntaxKind.DocComment);
}

/// <summary><c>error Name { variants }</c>.</summary>
public sealed class ErrorDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<UnionVariantSyntax>? _variants;

    internal ErrorDeclarationSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<UnionVariantSyntax> Variants => _variants ??= Children<UnionVariantSyntax>(SyntaxKind.UnionVariant);
}

/// <summary><c>enum Name { members }</c>.</summary>
public sealed class EnumDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<EnumMemberSyntax>? _members;

    internal EnumDeclarationSyntax(SyntaxNode node) : base(node) { }

    public const long MaxDiscriminant = int.MaxValue;

    public IReadOnlyList<EnumMemberSyntax> Members => _members ??= Children<EnumMemberSyntax>(SyntaxKind.EnumMember);

    public IReadOnlyList<(EnumMemberSyntax Member, long Value)> EffectiveDiscriminants()
    {
        var members = Members;
        var result = new List<(EnumMemberSyntax, long)>(members.Count);
        long next = 0;
        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            var value = member.Discriminant ?? next;
            next = value + 1;
            result.Add((member, value));
        }
        return result;
    }
}

/// <summary><c>Name = 2 as "alias"</c> in an enum.</summary>
public sealed class EnumMemberSyntax : SyntaxView
{
    internal EnumMemberSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => Token(TokenKind.TypeIdentifier);

    public string? Name => NameToken?.Value;

    public long? Discriminant =>
        Child(SyntaxKind.EnumDiscriminant)?.ChildToken(TokenKind.IntegerLiteral) is { } literal
        && long.TryParse(literal.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    /// <summary>The alias in Unicode normalization form C, as the Ast holds it.</summary>
    public string? Alias =>
        Child(SyntaxKind.EnumAlias)?.ChildToken(TokenKind.StringLiteral)?.Value.Normalize(System.Text.NormalizationForm.FormC);

    public string? WireString => Alias ?? Name;

    public DocCommentSyntax? Doc => Child<DocCommentSyntax>(SyntaxKind.DocComment);
}

/// <summary><c>trait Name { fields }</c>.</summary>
public sealed class TraitDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<FieldDeclarationSyntax>? _fields;

    internal TraitDeclarationSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<FieldDeclarationSyntax> Fields => _fields ??= Children<FieldDeclarationSyntax>(SyntaxKind.FieldDeclaration);
}

/// <summary><c>Name: Type</c> with its doc comment and tags, in a shape, an entity, a trait, a tag or a
/// variant.</summary>
public sealed class FieldDeclarationSyntax : SyntaxView
{
    private IReadOnlyList<TagApplicationSyntax>? _tags;

    internal FieldDeclarationSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => Token(TokenKind.TypeIdentifier);

    public string? Name => NameToken?.Value;

    public TypeReferenceSyntax? Type => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public IReadOnlyList<TagApplicationSyntax> Tags => _tags ??= Children<TagApplicationSyntax>(SyntaxKind.TagApplication);

    public DocCommentSyntax? Doc => Child<DocCommentSyntax>(SyntaxKind.DocComment);
}

/// <summary><c>name: @Tag Type</c> in a parameter list.</summary>
public sealed class ParameterSyntax : SyntaxView
{
    private IReadOnlyList<TagApplicationSyntax>? _tags;

    internal ParameterSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => AsName(Node.FirstToken());

    public string? Name => NameToken?.Value;

    public SourceLocation? NameEnd => NameToken?.EndLocation;

    public TypeReferenceSyntax? Type => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public IReadOnlyList<TagApplicationSyntax> Tags => _tags ??= Children<TagApplicationSyntax>(SyntaxKind.TagApplication);
}

/// <summary>A <c>pure</c>, <c>contextual</c> or <c>extern</c> function.</summary>
public sealed class FunctionDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<ParameterSyntax>? _params;
    private IReadOnlyList<TagApplicationSyntax>? _returnTags;
    private IReadOnlyList<TypeReferenceSyntax>? _rejectsChannels;
    private TypeReferenceSyntax[]? _moreRejects;
    private IReadOnlyList<string>? _capabilities;
    private IReadOnlyList<CheckClauseSyntax>? _checks;
    private IReadOnlyList<VerifyBlockSyntax>? _verifyBlocks;
    private IReadOnlyList<ForallBlockSyntax>? _forallBlocks;
    private IReadOnlyList<string>? _fulfills;

    internal FunctionDeclarationSyntax(SyntaxNode node) : base(node) { }

    public FunctionKind FunctionKind =>
        Token(TokenKind.Extern) is not null ? FunctionKind.Extern
        : Token(TokenKind.Contextual) is not null ? FunctionKind.Contextual
        : FunctionKind.Pure;

    public IReadOnlyList<ParameterSyntax> Params => _params ??= Parameters(Node);

    public TypeReferenceSyntax? ReturnType => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    /// <summary>The tags before the return type.</summary>
    public IReadOnlyList<TagApplicationSyntax> ReturnTags
    {
        get
        {
            if (_returnTags is not null)
                return _returnTags;
            var children = Node.ChildrenArray;
            var afterParams = false;
            List<TagApplicationSyntax>? tags = null;
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i] is not SyntaxNode child) continue;
                if (!afterParams)
                {
                    if (child.Kind == SyntaxKind.ParameterList)
                        afterParams = true;
                    continue;
                }
                if (child.Kind == SyntaxKind.TagApplication && Of(child) is TagApplicationSyntax tag)
                {
                    tags ??= [];
                    tags.Add(tag);
                }
            }
            return _returnTags = tags is null ? [] : tags;
        }
    }

    /// <summary>Every error channel declared after <c>rejects</c>, in written order.</summary>
    public IReadOnlyList<TypeReferenceSyntax> RejectsChannels =>
        _rejectsChannels ??= Child(SyntaxKind.RejectsClause) is { } clause
            ? ChildrenOf<TypeReferenceSyntax>(clause, SyntaxKind.TypeReference)
            : [];

    /// <summary>The first error channel after <c>rejects</c>, or null.</summary>
    public TypeReferenceSyntax? Rejects => RejectsChannels is { Count: > 0 } channels ? channels[0] : null;

    /// <summary>The error channels after the first, each after a <c>|</c>.</summary>
    public IReadOnlyList<TypeReferenceSyntax> MoreRejects
    {
        get
        {
            if (_moreRejects is not null)
                return _moreRejects;
            var channels = RejectsChannels;
            if (channels.Count <= 1)
                return _moreRejects = [];
            var rest = new TypeReferenceSyntax[channels.Count - 1];
            for (var i = 1; i < channels.Count; i++)
                rest[i - 1] = channels[i];
            return _moreRejects = rest;
        }
    }

    public SourceLocation? RejectsClauseLocation => Child(SyntaxKind.RejectsClause)?.Location;

    /// <summary>The capabilities after <c>using</c>.</summary>
    public IReadOnlyList<string> Capabilities => _capabilities ??= UsingCapabilities(Child(SyntaxKind.UsingClause));

    public SourceLocation? CapabilitiesClauseLocation => Child(SyntaxKind.UsingClause)?.Location;

    public IReadOnlyList<CheckClauseSyntax> Checks => _checks ??= Children<CheckClauseSyntax>(SyntaxKind.CheckClause);

    /// <summary>Every verify block: those before the body, which TRULIC2212 refuses, then those inside it.</summary>
    public IReadOnlyList<VerifyBlockSyntax> VerifyBlocks => _verifyBlocks ??= Verification<VerifyBlockSyntax>(SyntaxKind.VerifyBlock);

    /// <summary>Every <c>verify … forall</c> block, in the order of <see cref="VerifyBlocks"/>.</summary>
    public IReadOnlyList<ForallBlockSyntax> ForallBlocks => _forallBlocks ??= Verification<ForallBlockSyntax>(SyntaxKind.VerifyForallBlock);

    /// <summary>The part of the body that runs: from its <c>{</c> to its first verify or <c>forall</c> block, else to
    /// its <c>}</c>. Null without a body.</summary>
    public SourceSpan? StatementsSpan =>
        Body?.Node is not { } body
            ? null
            : body.ChildNodes().FirstOrDefault(child => child.Kind is SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock) is { } first
                ? new SourceSpan(body.Span.Start, first.FullSpan.Start - body.Span.Start)
                : body.Span;

    /// <summary>The verify and <c>forall</c> blocks written between the signature and the body of a function
    /// that has a body, in written order.</summary>
    public IReadOnlyList<SyntaxNode> VerificationBeforeBody =>
        Body is null
            ? []
            : [.. Node.ChildNodes().Where(child => child.Kind is SyntaxKind.VerifyBlock or SyntaxKind.VerifyForallBlock)];

    private IReadOnlyList<T> Verification<T>(SyntaxKind kind) where T : SyntaxView
    {
        var header = Children<T>(kind);
        if (Body is not { } body)
            return header;
        var inside = ChildrenOf<T>(body.Node, kind);
        return inside.Count == 0 ? header : header.Count == 0 ? inside : [.. header, .. inside];
    }

    /// <summary>The body, or null for an extern function.</summary>
    public BlockSyntax? Body => Child<BlockSyntax>(SyntaxKind.Block);

    public IReadOnlyList<string> Fulfills => _fulfills ??= FulfillsReferences(Child(SyntaxKind.FulfillsClause));

    public SourceLocation? FulfillsClauseLocation => Child(SyntaxKind.FulfillsClause)?.Location;

    /// <summary>The reason after <c>because</c> on an extern function, or null.</summary>
    public string? Because => BecauseText(Child(SyntaxKind.BecauseClause));

    public SourceLocation? BecauseClauseLocation => Child(SyntaxKind.BecauseClause)?.Location;

    internal static IReadOnlyList<ParameterSyntax> Parameters(SyntaxNode node) =>
        node.ChildNode(SyntaxKind.ParameterList) is { } list
            ? ChildrenOf<ParameterSyntax>(list, SyntaxKind.Parameter)
            : [];

    internal static IReadOnlyList<string> UsingCapabilities(SyntaxNode? clause) =>
        clause is null ? [] : [.. clause.ChildTokens(TokenKind.TypeIdentifier).Select(t => t.Value)];

    internal static IReadOnlyList<string> FulfillsReferences(SyntaxNode? clause) =>
        clause is null ? [] : [.. clause.ChildTokens(TokenKind.StringLiteral).Select(t => t.Value)];

    internal static string? BecauseText(SyntaxNode? clause) => clause?.ChildToken(TokenKind.StringLiteral)?.Value;
}

/// <summary><c>tag Name propagates redacts</c> or <c>tag Name { fields }</c>.</summary>
public sealed class TagDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<FieldDeclarationSyntax>? _fields;

    internal TagDeclarationSyntax(SyntaxNode node) : base(node) { }

    public bool Propagates => Token(TokenKind.Propagates) is not null;

    public bool Redacts => Token(TokenKind.Redacts) is not null;

    public IReadOnlyList<SyntaxToken> Destinations => [.. Node.ChildTokens(TokenKind.TypeIdentifier).Skip(1)];

    public IReadOnlyList<FieldDeclarationSyntax> Fields => _fields ??= Children<FieldDeclarationSyntax>(SyntaxKind.FieldDeclaration);
}

/// <summary><c>const Name: Type = value</c>.</summary>
public sealed class ConstDeclarationSyntax : DeclarationSyntax
{
    internal ConstDeclarationSyntax(SyntaxNode node) : base(node) { }

    public TypeReferenceSyntax? Type => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public SyntaxView? Value => ValueAt(0);
}

/// <summary><c>@Name(Args)</c>.</summary>
public sealed class TagApplicationSyntax : SyntaxView
{
    private FieldAssignmentSyntax[]? _args;

    internal TagApplicationSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => Token(TokenKind.TypeIdentifier);

    public string? Name => NameToken?.Value;

    public IReadOnlyList<FieldAssignmentSyntax> Args => _args ??= [.. ItemsOf(SyntaxKind.TagArgumentList).OfType<FieldAssignmentSyntax>()];
}

/// <summary><c>check "label" condition rejects error because "reason"</c>.</summary>
public sealed class CheckClauseSyntax : SyntaxView
{
    internal CheckClauseSyntax(SyntaxNode node) : base(node) { }

    public string? Label => Token(TokenKind.StringLiteral)?.Value;

    public SyntaxView? Condition => ValueAt(0);

    public SyntaxView? RejectsExpr => ValueAfter(TokenKind.Rejects);

    public string? Because => FunctionDeclarationSyntax.BecauseText(Child(SyntaxKind.BecauseClause));

    public SourceLocation? BecauseClauseLocation => Child(SyntaxKind.BecauseClause)?.Location;
}

/// <summary><c>implement Trait { mappings }</c>.</summary>
public sealed class ImplementBlockSyntax : SyntaxView
{
    private IReadOnlyList<FieldAliasMappingSyntax>? _mappings;

    internal ImplementBlockSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? TraitNameToken => Token(TokenKind.TypeIdentifier);

    public string? TraitName => TraitNameToken?.Value;

    public IReadOnlyList<FieldAliasMappingSyntax> Mappings => _mappings ??= Children<FieldAliasMappingSyntax>(SyntaxKind.FieldAliasMapping);
}

/// <summary><c>TraitField = Source.Path</c>.</summary>
public sealed class FieldAliasMappingSyntax : SyntaxView
{
    private IReadOnlyList<SyntaxToken>? _sourcePathTokens;
    private IReadOnlyList<string>? _sourcePath;

    internal FieldAliasMappingSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? TraitFieldToken => AsName(Node.FirstToken());

    public string? TraitField => TraitFieldToken?.Value;

    public IReadOnlyList<SyntaxToken> SourcePathTokens => _sourcePathTokens ??= NameTokens(Child(SyntaxKind.FieldPath));

    public IReadOnlyList<string> SourcePath => _sourcePath ??= Names(Child(SyntaxKind.FieldPath));
}

/// <summary><c>example Name: Type { fields }</c>.</summary>
public sealed class ExampleBlockSyntax : SyntaxView
{
    private IReadOnlyList<FieldAssignmentSyntax>? _assignments;

    internal ExampleBlockSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => Token(TokenKind.TypeIdentifier);

    public string? Name => NameToken?.Value;

    public TypeReferenceSyntax? Type => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public IReadOnlyList<FieldAssignmentSyntax> Assignments => _assignments ??= Children<FieldAssignmentSyntax>(SyntaxKind.FieldAssignment);

    public DocCommentSyntax? Doc => Child<DocCommentSyntax>(SyntaxKind.DocComment);
}

/// <summary><c>projection Name handles Events rejects Error { … }</c>.</summary>
public sealed class ProjectionDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<FieldAssignmentSyntax>? _init;
    private IReadOnlyList<WhenHandlerSyntax>? _handlers;
    private IReadOnlyList<VerifyBlockSyntax>? _verifyBlocks;

    internal ProjectionDeclarationSyntax(SyntaxNode node) : base(node) { }

    public TypeReferenceSyntax? EventUnion => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public TypeReferenceSyntax? Rejects =>
        Token(TokenKind.Rejects) is null ? null : Children<TypeReferenceSyntax>(SyntaxKind.TypeReference).Skip(1).FirstOrDefault();

    public SourceLocation? RejectsClauseLocation => Token(TokenKind.Rejects)?.Location;

    /// <summary>The fields of <c>init { … }</c>.</summary>
    public IReadOnlyList<FieldAssignmentSyntax> Init =>
        _init ??= Child(SyntaxKind.ProjectionInit) is { } init ? ChildrenOf<FieldAssignmentSyntax>(init, SyntaxKind.FieldAssignment) : [];

    public SourceLocation? InitLocation => Child(SyntaxKind.ProjectionInit)?.Location;

    public SourceLocation? InitEnd => Child(SyntaxKind.ProjectionInit)?.EndLocation;

    public IReadOnlyList<WhenHandlerSyntax> Handlers => _handlers ??= Children<WhenHandlerSyntax>(SyntaxKind.WhenHandler);

    public IReadOnlyList<VerifyBlockSyntax> VerifyBlocks => _verifyBlocks ??= Children<VerifyBlockSyntax>(SyntaxKind.VerifyBlock);
}

/// <summary><c>when Variant(binding) { … }</c> in a projection.</summary>
public sealed class WhenHandlerSyntax : SyntaxView
{
    internal WhenHandlerSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? EventVariantNameToken => Token(TokenKind.TypeIdentifier);

    public string? EventVariantName => EventVariantNameToken?.Value;

    public SyntaxToken? BindingNameToken => Token(TokenKind.Identifier);

    public string? BindingName => BindingNameToken?.Value;

    public BlockSyntax? Body => Child<BlockSyntax>(SyntaxKind.Block);
}
