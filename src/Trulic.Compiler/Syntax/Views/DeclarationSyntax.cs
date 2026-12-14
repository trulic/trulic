using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax.Parsing;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Syntax.Views;

/// <summary>The module: its header, imports, rationale and declarations. The Ast record is
/// <see cref="ModuleDecl"/>.</summary>
public sealed class ModuleSyntax : SyntaxView
{
    private IReadOnlyList<ImportSyntax>? _imports;
    private IReadOnlyList<DeclarationSyntax>? _declarations;

    internal ModuleSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The module of <paramref name="tree"/>, or null when the tree has none.</summary>
    public static ModuleSyntax? Of(SyntaxTree tree) => Of(tree.Root.ChildNode(SyntaxKind.Module)) as ModuleSyntax;

    public string? Name => Dotted(Header?.ChildNode(SyntaxKind.QualifiedName));

    public bool IsExtern => Header?.ChildToken(TokenKind.Extern) is not null;

    /// <summary>The host files after <c>impl</c> in an extern module's header.</summary>
    public IReadOnlyList<string> ImplPaths =>
        Header?.ChildNode(SyntaxKind.ImplClause) is { } clause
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

    private SyntaxNode? Header => Child(SyntaxKind.ModuleHeader);
}

/// <summary><c>import Path as Alias { Types }</c>. The Ast record is <see cref="ImportDecl"/>.</summary>
public sealed class ImportSyntax : SyntaxView
{
    internal ImportSyntax(SyntaxNode node) : base(node) { }

    public string? ModulePath => Dotted(Child(SyntaxKind.QualifiedName));

    public string? Alias => Token(TokenKind.As) is null ? null : Token(TokenKind.TypeIdentifier)?.Value;

    public IReadOnlyList<string> TypeList =>
        Child(SyntaxKind.ImportList) is { } list ? [.. list.ChildTokens(TokenKind.TypeIdentifier).Select(t => t.Value)] : [];
}

/// <summary><c>rationale { … }</c>. The Ast record is <see cref="RationaleBlock"/>.</summary>
public sealed class RationaleSyntax : SyntaxView
{
    internal RationaleSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The text with its common indent and its outer white space removed.</summary>
    public string Text => Parser.NormalizeRationale(Token(TokenKind.RationaleText)?.Value ?? "");
}

/// <summary>The <c>///</c> lines before a construct. The Ast record is <see cref="Ast.DocComment"/>.</summary>
public sealed class DocCommentSyntax : SyntaxView
{
    internal DocCommentSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The text of each line, joined with line breaks.</summary>
    public string Text => string.Join("\n", Node.ChildTokens(TokenKind.DocComment).Select(t => t.Value));
}

/// <summary><c>type Name: Base</c> with its checks and verify blocks. The Ast record is
/// <see cref="TypeAliasDecl"/>.</summary>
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
    private IReadOnlyList<FieldDeclarationSyntax>? _fields;
    private IReadOnlyList<CheckClauseSyntax>? _checks;

    private protected RecordDeclarationSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<string> TypeParams => TypeParameters(Node);

    public IReadOnlyList<TypeReferenceSyntax> TraitImpls =>
        Child(SyntaxKind.TraitList) is { } list ? ChildrenOf<TypeReferenceSyntax>(list, SyntaxKind.TypeReference) : [];

    public IReadOnlyList<FieldDeclarationSyntax> Fields => _fields ??= Children<FieldDeclarationSyntax>(SyntaxKind.FieldDeclaration);

    public IReadOnlyList<CheckClauseSyntax> Checks => _checks ??= Children<CheckClauseSyntax>(SyntaxKind.CheckClause);

    public TransitionsBlockSyntax? Transitions => Child<TransitionsBlockSyntax>(SyntaxKind.TransitionsBlock);

    public IReadOnlyList<ExampleBlockSyntax> Examples => Children<ExampleBlockSyntax>(SyntaxKind.ExampleBlock);

    public IReadOnlyList<ImplementBlockSyntax> ImplementBlocks => Children<ImplementBlockSyntax>(SyntaxKind.ImplementBlock);

    internal static IReadOnlyList<string> TypeParameters(SyntaxNode node) =>
        node.ChildNode(SyntaxKind.TypeParameterList) is { } list
            ? [.. list.ChildTokens(TokenKind.TypeIdentifier).Select(t => t.Value)]
            : [];
}

/// <summary><c>shape Name { … }</c>. The Ast record is <see cref="ShapeDecl"/>.</summary>
public sealed class ShapeDeclarationSyntax : RecordDeclarationSyntax
{
    internal ShapeDeclarationSyntax(SyntaxNode node) : base(node) { }
}

/// <summary><c>entity Name(Id) { … }</c>. The Ast record is <see cref="EntityDecl"/>.</summary>
public sealed class EntityDeclarationSyntax : RecordDeclarationSyntax
{
    internal EntityDeclarationSyntax(SyntaxNode node) : base(node) { }

    /// <summary>The fields of the identity clause, or null without one.</summary>
    public IReadOnlyList<string>? ExplicitIdentityFields =>
        Child(SyntaxKind.IdentityClause) is { } clause ? [.. clause.ChildTokens(TokenKind.TypeIdentifier).Select(t => t.Value)] : null;
}

/// <summary><c>union Name { variants }</c> or <c>union Name(Types)</c>. The Ast record is
/// <see cref="UnionDecl"/>.</summary>
public sealed class UnionDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<UnionVariantSyntax>? _variants;

    internal UnionDeclarationSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<string> TypeParams => RecordDeclarationSyntax.TypeParameters(Node);

    public IReadOnlyList<UnionVariantSyntax> Variants => _variants ??= Children<UnionVariantSyntax>(SyntaxKind.UnionVariant);

    public IReadOnlyList<TypeReferenceSyntax> TypeCases =>
        Child(SyntaxKind.UnionTypeCases) is { } list ? ChildrenOf<TypeReferenceSyntax>(list, SyntaxKind.TypeReference) : [];

    public TransitionsBlockSyntax? Transitions => Child<TransitionsBlockSyntax>(SyntaxKind.TransitionsBlock);
}

/// <summary>A variant <c>Name(Fields)</c> of a union or an error. The Ast record is
/// <see cref="UnionVariant"/>.</summary>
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

/// <summary><c>error Name { variants }</c>. The Ast record is <see cref="ErrorDecl"/>.</summary>
public sealed class ErrorDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<UnionVariantSyntax>? _variants;

    internal ErrorDeclarationSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<UnionVariantSyntax> Variants => _variants ??= Children<UnionVariantSyntax>(SyntaxKind.UnionVariant);
}

/// <summary><c>enum Name { members }</c>. The Ast record is <see cref="EnumDecl"/>.</summary>
public sealed class EnumDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<EnumMemberSyntax>? _members;

    internal EnumDeclarationSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<EnumMemberSyntax> Members => _members ??= Children<EnumMemberSyntax>(SyntaxKind.EnumMember);
}

/// <summary><c>Name = 2 as "alias"</c> in an enum. The Ast record is <see cref="EnumMember"/>.</summary>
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

    public DocCommentSyntax? Doc => Child<DocCommentSyntax>(SyntaxKind.DocComment);
}

/// <summary><c>trait Name { fields }</c>. The Ast record is <see cref="TraitDecl"/>.</summary>
public sealed class TraitDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<FieldDeclarationSyntax>? _fields;

    internal TraitDeclarationSyntax(SyntaxNode node) : base(node) { }

    public IReadOnlyList<FieldDeclarationSyntax> Fields => _fields ??= Children<FieldDeclarationSyntax>(SyntaxKind.FieldDeclaration);
}

/// <summary><c>Name: Type</c> with its doc comment and tags, in a shape, an entity, a trait, a tag or a
/// variant. The Ast record is <see cref="FieldDecl"/>; its <see cref="FieldDecl.Default"/> has no
/// syntax.</summary>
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

/// <summary><c>name: @Tag Type</c> in a parameter list. The Ast record is <see cref="ParamDecl"/>.</summary>
public sealed class ParameterSyntax : SyntaxView
{
    private IReadOnlyList<TagApplicationSyntax>? _tags;

    internal ParameterSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => AsName(Node.FirstToken());

    public string? Name => NameToken?.Value;

    public TypeReferenceSyntax? Type => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public IReadOnlyList<TagApplicationSyntax> Tags => _tags ??= Children<TagApplicationSyntax>(SyntaxKind.TagApplication);
}

/// <summary>A <c>pure</c>, <c>contextual</c> or <c>extern</c> function. The Ast record is
/// <see cref="FunctionDecl"/>.</summary>
public sealed class FunctionDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<ParameterSyntax>? _params;
    private IReadOnlyList<CheckClauseSyntax>? _checks;
    private IReadOnlyList<VerifyBlockSyntax>? _verifyBlocks;
    private IReadOnlyList<ForallBlockSyntax>? _forallBlocks;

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
            return tags is null ? [] : tags;
        }
    }

    /// <summary>The first error channel after <c>rejects</c>, or null.</summary>
    public TypeReferenceSyntax? Rejects => RejectsChannels is { Count: > 0 } channels ? channels[0] : null;

    /// <summary>The error channels after the first, each after a <c>|</c>.</summary>
    public IReadOnlyList<TypeReferenceSyntax> MoreRejects => RejectsChannels is { Count: > 1 } channels ? [.. channels.Skip(1)] : [];

    /// <summary>The capabilities after <c>using</c>.</summary>
    public IReadOnlyList<string> Capabilities => UsingCapabilities(Child(SyntaxKind.UsingClause));

    public IReadOnlyList<CheckClauseSyntax> Checks => _checks ??= Children<CheckClauseSyntax>(SyntaxKind.CheckClause);

    public IReadOnlyList<VerifyBlockSyntax> VerifyBlocks => _verifyBlocks ??= Children<VerifyBlockSyntax>(SyntaxKind.VerifyBlock);

    public IReadOnlyList<ForallBlockSyntax> ForallBlocks => _forallBlocks ??= Children<ForallBlockSyntax>(SyntaxKind.VerifyForallBlock);

    /// <summary>The body, or null for an extern function.</summary>
    public BlockSyntax? Body => Child<BlockSyntax>(SyntaxKind.Block);

    public IReadOnlyList<string> Fulfills => FulfillsReferences(Child(SyntaxKind.FulfillsClause));

    /// <summary>The reason after <c>because</c> on an extern function, or null.</summary>
    public string? Because => BecauseText(Child(SyntaxKind.BecauseClause));

    private IReadOnlyList<TypeReferenceSyntax> RejectsChannels =>
        Child(SyntaxKind.RejectsClause) is { } clause
            ? ChildrenOf<TypeReferenceSyntax>(clause, SyntaxKind.TypeReference)
            : [];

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

/// <summary><c>tag Name propagates blocks [Caps]</c> or <c>tag Name { fields }</c>. The Ast record is
/// <see cref="TagDecl"/>.</summary>
public sealed class TagDeclarationSyntax : DeclarationSyntax
{
    private IReadOnlyList<FieldDeclarationSyntax>? _fields;

    internal TagDeclarationSyntax(SyntaxNode node) : base(node) { }

    public bool Propagates => Token(TokenKind.Propagates) is not null;

    /// <summary>The capabilities after <c>blocks</c>.</summary>
    public IReadOnlyList<string> Blocks => [.. Node.ChildTokens(TokenKind.TypeIdentifier).Skip(1).Select(t => t.Value)];

    public IReadOnlyList<FieldDeclarationSyntax> Fields => _fields ??= Children<FieldDeclarationSyntax>(SyntaxKind.FieldDeclaration);
}

/// <summary><c>@Name(Args)</c>. The Ast record is <see cref="TagApplication"/>.</summary>
public sealed class TagApplicationSyntax : SyntaxView
{
    internal TagApplicationSyntax(SyntaxNode node) : base(node) { }

    public SyntaxToken? NameToken => Token(TokenKind.TypeIdentifier);

    public string? Name => NameToken?.Value;

    public IReadOnlyList<FieldAssignmentSyntax> Args => [.. ItemsOf(SyntaxKind.TagArgumentList).OfType<FieldAssignmentSyntax>()];
}

/// <summary><c>check "label" condition rejects error because "reason"</c>. The Ast record is
/// <see cref="CheckClause"/>.</summary>
public sealed class CheckClauseSyntax : SyntaxView
{
    internal CheckClauseSyntax(SyntaxNode node) : base(node) { }

    public string? Label => Token(TokenKind.StringLiteral)?.Value;

    public SyntaxView? Condition => ValueAt(0);

    public SyntaxView? RejectsExpr => ValueAfter(TokenKind.Rejects);

    public string? Because => FunctionDeclarationSyntax.BecauseText(Child(SyntaxKind.BecauseClause));
}

/// <summary><c>implement Trait { mappings }</c>. The Ast record is <see cref="ImplementBlock"/>.</summary>
public sealed class ImplementBlockSyntax : SyntaxView
{
    internal ImplementBlockSyntax(SyntaxNode node) : base(node) { }

    public string? TraitName => Token(TokenKind.TypeIdentifier)?.Value;

    public IReadOnlyList<FieldAliasMappingSyntax> Mappings => Children<FieldAliasMappingSyntax>(SyntaxKind.FieldAliasMapping);
}

/// <summary><c>TraitField = Source.Path</c>. The Ast record is <see cref="FieldAliasMapping"/>.</summary>
public sealed class FieldAliasMappingSyntax : SyntaxView
{
    internal FieldAliasMappingSyntax(SyntaxNode node) : base(node) { }

    public string? TraitField => AsName(Node.FirstToken())?.Value;

    public IReadOnlyList<string> SourcePath => Names(Child(SyntaxKind.FieldPath));
}

/// <summary><c>example Name: Type { fields }</c>. The Ast record is <see cref="ExampleBlock"/>.</summary>
public sealed class ExampleBlockSyntax : SyntaxView
{
    internal ExampleBlockSyntax(SyntaxNode node) : base(node) { }

    public string? Name => Token(TokenKind.TypeIdentifier)?.Value;

    public TypeReferenceSyntax? Type => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public IReadOnlyList<FieldAssignmentSyntax> Assignments => Children<FieldAssignmentSyntax>(SyntaxKind.FieldAssignment);

    public DocCommentSyntax? Doc => Child<DocCommentSyntax>(SyntaxKind.DocComment);
}

/// <summary><c>projection Name handles Events rejects Error { … }</c>. The Ast record is
/// <see cref="ProjectionDecl"/>.</summary>
public sealed class ProjectionDeclarationSyntax : DeclarationSyntax
{
    internal ProjectionDeclarationSyntax(SyntaxNode node) : base(node) { }

    public TypeReferenceSyntax? EventUnion => Child<TypeReferenceSyntax>(SyntaxKind.TypeReference);

    public TypeReferenceSyntax? Rejects =>
        Token(TokenKind.Rejects) is null ? null : Children<TypeReferenceSyntax>(SyntaxKind.TypeReference).Skip(1).FirstOrDefault();

    /// <summary>The fields of <c>init { … }</c>. The Ast's <see cref="ProjectionDecl.InitBlock"/> is a
    /// made-up block that builds a made-up <c>_Init</c> record from them.</summary>
    public IReadOnlyList<FieldAssignmentSyntax> Init =>
        Child(SyntaxKind.ProjectionInit) is { } init ? ChildrenOf<FieldAssignmentSyntax>(init, SyntaxKind.FieldAssignment) : [];

    public IReadOnlyList<WhenHandlerSyntax> Handlers => Children<WhenHandlerSyntax>(SyntaxKind.WhenHandler);

    public IReadOnlyList<VerifyBlockSyntax> VerifyBlocks => Children<VerifyBlockSyntax>(SyntaxKind.VerifyBlock);
}

/// <summary><c>when Variant(binding) { … }</c> in a projection. The Ast record is
/// <see cref="WhenHandler"/>.</summary>
public sealed class WhenHandlerSyntax : SyntaxView
{
    internal WhenHandlerSyntax(SyntaxNode node) : base(node) { }

    public string? EventVariantName => Token(TokenKind.TypeIdentifier)?.Value;

    public string? BindingName => Token(TokenKind.Identifier)?.Value;

    public BlockSyntax? Body => Child<BlockSyntax>(SyntaxKind.Block);
}
