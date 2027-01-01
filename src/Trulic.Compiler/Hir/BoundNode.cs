using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

/// <summary>A node of the typed high-level IR: one construct an author wrote, with the meaning the binder
/// gives it. <see cref="Syntax"/> is the construct's canonical lossless CST node, so a reader takes spans and
/// spellings from it and every semantic fact from the node.</summary>
internal abstract record BoundNode(SyntaxNode Syntax)
{
    /// <summary>The construct stands for nothing an author wrote: an engine built it, such as the receiver of a field
    /// the SMT encoder reads off a record input. Its <see cref="Syntax"/> is <see cref="Synthesis.NoSyntax"/>, every
    /// read of the typing at it gives nothing, and its written form is its own shape.</summary>
    public bool Synthesized { get; init; }

    /// <summary>Where a synthesized construct stands, the place the construct it was made for has.</summary>
    public SourceLocation? SynthesizedAt { get; init; }

    /// <summary>Where a synthesized construct ends, or null when it states no end.</summary>
    public SourceLocation? SynthesizedEnd { get; init; }

    /// <summary>The typed CST view of <see cref="Syntax"/>, or null when synthesized or for a kind without a view.</summary>
    public SyntaxView? View => Synthesized ? null : SyntaxView.Of(Syntax);

    public SourceLocation Location => Synthesized
        ? SynthesizedAt ?? new SourceLocation(0, 0)
        : SyntaxView.Of(Syntax)?.Location ?? Syntax.Location;

    public SourceLocation? End => Synthesized
        ? SynthesizedEnd
        : SyntaxView.Of(Syntax)?.End ?? Syntax.EndLocation;

    /// <summary>Where the author wrote the construct when the parser starts it elsewhere, such as a verify row's
    /// input; null when it starts where it was written, and for a synthesized construct.</summary>
    public SourceLocation? WrittenLocation => Synthesized ? null : SyntaxView.Of(Syntax)?.WrittenLocation;

    /// <summary>Whether the author wrote the construct as a name or a dotted name.</summary>
    public bool IsWrittenName => FormName is "IdentifierExpr" or "QualifiedIdentifierExpr";

    /// <summary>The name, or the first part of the dotted name, that the author wrote; null for any other construct. A
    /// synthesized field read in the dotted form <c>self.Field</c> has <c>self</c> as its head, as a written one does.
    /// </summary>
    public string? WrittenHead => Synthesized
        ? this is BoundFieldReference { WrittenWithSelf: true, SelfObject: null }
            ? "self"
            : WrittenName ?? (WrittenPath is { Count: > 0 } parts ? parts[0] : null)
        : SyntaxView.Of(Syntax) switch
        {
            NameExpressionSyntax id => id.Name,
            NamePatternSyntax id => id.Name,
            WildcardPatternSyntax => "_",
            QualifiedNameExpressionSyntax { Parts.Count: > 0 } path => path.Parts[0],
            CasePatternSyntax { Parts.Count: > 0 } c => c.Parts[0],
            _ => null,
        };

    /// <summary>Whether the author wrote the construct as a name, a member access, a call or an index: the forms that
    /// a <c>.member</c> can follow.</summary>
    public bool IsWrittenReceiver => FormName is "IdentifierExpr" or "MemberAccessExpr" or "CallExpr" or "IndexExpr";

    /// <summary>The canonical name of the written form, such as <c>CallExpr</c> or <c>Block</c>, as a refusal names a
    /// form it does not read. A synthesized construct names the form it would be written as.</summary>
    public string FormName => Synthesized ? Synthesis.FormNameOf(this) : Synthesis.FormNameOfSyntax(Syntax);

    /// <summary>The name the construct is written as when it is one bare name, such as <c>total</c> or <c>_</c>; null
    /// for any other form.</summary>
    public string? WrittenName => Synthesized
        ? this switch
        {
            BoundReference { SelfObject: null, Name: var name } and not BoundFieldReference { WrittenWithSelf: true } => name,
            _ => null,
        }
        : SyntaxView.Of(Syntax) switch
        {
            NameExpressionSyntax id => id.Name,
            NamePatternSyntax id => id.Name,
            WildcardPatternSyntax => "_",
            CasePatternSyntax { Parts.Count: 1 } c => c.Parts[0],
            _ => null,
        };

    /// <summary>The parts of the dotted name the construct is written as, such as <c>order.Total</c>; null for any
    /// other form.</summary>
    public IReadOnlyList<string>? WrittenPath => Synthesized
        ? this is BoundPath path ? path.Parts : null
        : SyntaxView.Of(Syntax) switch
        {
            QualifiedNameExpressionSyntax dotted => dotted.Parts,
            CasePatternSyntax { Parts.Count: > 1 } c => c.Parts,
            _ => null,
        };

    /// <summary>The span of part <paramref name="index"/> when the construct is written as a dotted name with
    /// recorded part spans; null otherwise.</summary>
    public NameSpan? WrittenPartSpan(int index) => Synthesized
        ? null
        : SyntaxView.Of(Syntax) switch
        {
            QualifiedNameExpressionSyntax dotted => dotted.PartSpan(index),
            CasePatternSyntax c => c.PartSpan(index),
            FieldAssignmentSyntax field => field.PartSpan(index),
            FieldExpectationSyntax expectation => expectation.PathSpan(index),
            _ => null,
        };

    /// <summary>The parts of the dotted name a call is written to, such as <c>Status.Rejected</c> in
    /// <c>Status.Rejected(reason)</c>; null for any other form.</summary>
    public IReadOnlyList<string>? WrittenCallPath => Synthesized
        ? this is BoundCall { Callee: BoundPath { Synthesized: true } path } ? path.Parts : null
        : SyntaxView.Of(Syntax) switch
        {
            CallExpressionSyntax { Target: QualifiedNameExpressionSyntax dotted } => dotted.Parts,
            CasePayloadPatternSyntax { Target: CasePatternSyntax { Parts.Count: > 1 } c } => c.Parts,
            CasePayloadPatternSyntax { Target: QualifiedNameExpressionSyntax { Parts.Count: > 1 } dotted } => dotted.Parts,
            _ => null,
        };
}

/// <summary>What a construct an engine builds, rather than an author writes, stands on.</summary>
internal static class Synthesis
{
    /// <summary>The syntax of every synthesized construct: it is no construct, and no read keys anything on it.</summary>
    public static readonly SyntaxNode NoSyntax = new SyntaxTree("", new GreenNode(SyntaxKind.SourceFile, []), []).Root;

    /// <summary>The form a synthesized construct would be written as.</summary>
    public static string FormNameOf(BoundNode node) => node switch
    {
        BoundLiteral => "LiteralExpr",
        BoundFieldReference { WrittenWithSelf: true, SelfObject: not null } => "MemberAccessExpr",
        BoundFieldReference { WrittenWithSelf: true } => "QualifiedIdentifierExpr",
        BoundReference => "IdentifierExpr",
        BoundPath => "QualifiedIdentifierExpr",
        BoundMemberAccess => "MemberAccessExpr",
        BoundIndex => "IndexExpr",
        BoundBinary => "BinaryExpr",
        BoundUnary => "UnaryExpr",
        BoundCall => "CallExpr",
        BoundConditional => "IfExpr",
        BoundMatch => "MatchExpr",
        BoundBlock => "Block",
        BoundLet => "LetStatement",
        _ => node.GetType().Name,
    };

    /// <summary>The canonical form name of a written CST node.</summary>
    public static string FormNameOfSyntax(SyntaxNode node) => node.Kind switch
    {
        SyntaxKind.LiteralExpression or SyntaxKind.LiteralPattern => "LiteralExpr",
        SyntaxKind.NameExpression or SyntaxKind.NamePattern or SyntaxKind.WildcardPattern => "IdentifierExpr",
        SyntaxKind.CasePattern => SyntaxView.Of(node) is CasePatternSyntax { Parts.Count: > 1 }
            ? "QualifiedIdentifierExpr"
            : "IdentifierExpr",
        SyntaxKind.QualifiedNameExpression => "QualifiedIdentifierExpr",
        SyntaxKind.ItExpression => "ItExpr",
        SyntaxKind.BinaryExpression or SyntaxKind.BinaryPattern or SyntaxKind.ComparisonPattern => "BinaryExpr",
        SyntaxKind.UnaryExpression or SyntaxKind.UnaryPattern => "UnaryExpr",
        SyntaxKind.CallExpression or SyntaxKind.CasePayloadPattern => "CallExpr",
        SyntaxKind.MemberAccessExpression or SyntaxKind.MemberAccessPattern => "MemberAccessExpr",
        SyntaxKind.IndexExpression => "IndexExpr",
        SyntaxKind.FieldAssignment or SyntaxKind.FieldPattern or SyntaxKind.MapEntry
            or SyntaxKind.VerifyLabeledInput => "FieldAssignment",
        SyntaxKind.PathSegment => "PathSegment",
        SyntaxKind.IndexedFieldAssignment => "IndexedFieldAssignment",
        SyntaxKind.WithExpression => "WithExpr",
        SyntaxKind.MatchExpression => "MatchExpr",
        SyntaxKind.MatchArm => "MatchArm",
        SyntaxKind.TableExpression => "TableExpr",
        SyntaxKind.TableRow => "TableRow",
        SyntaxKind.ConstructExpression or SyntaxKind.BareConstructExpression or SyntaxKind.RecordPattern => "ConstructExpr",
        SyntaxKind.SomeExpression or SyntaxKind.SomePattern => "SomeExpr",
        SyntaxKind.NoneExpression or SyntaxKind.NonePattern => "NoneExpr",
        SyntaxKind.BoundCasePattern => "BindingPattern",
        SyntaxKind.TypeCasePattern => "TypeCasePattern",
        SyntaxKind.TernaryExpression => "IfExpr",
        SyntaxKind.SetExpression => "SetExpr",
        SyntaxKind.ListExpression or SyntaxKind.ListPattern or SyntaxKind.VerifyFactSequence => "ListExpr",
        SyntaxKind.LambdaExpression => "LambdaExpr",
        SyntaxKind.RoundedExpression => "RoundedExpr",
        SyntaxKind.Block => "Block",
        SyntaxKind.LetStatement => "LetStatement",
        SyntaxKind.ReturnStatement => "ReturnStatement",
        SyntaxKind.RejectStatement => "RejectStatement",
        SyntaxKind.EmitStatement => "EmitStatement",
        SyntaxKind.IfStatement => "IfStatement",
        SyntaxKind.ExpressionStatement => "ExprStatement",
        SyntaxKind.TypeReference => "TypeRef",
        SyntaxKind.CheckClause => "CheckClause",
        SyntaxKind.TagApplication => "TagApplication",
        SyntaxKind.VerifyRow => "VerifyAssertion",
        SyntaxKind.FieldExpectation or SyntaxKind.NestedFieldExpectation or SyntaxKind.FieldComparisonExpectation => "VerifyPatternItem",
        SyntaxKind.EqualsExpectation or SyntaxKind.IsExpectation or SyntaxKind.IsNotExpectation
            or SyntaxKind.IsPatternExpectation or SyntaxKind.ComparisonExpectation
            or SyntaxKind.RejectsExpectation or SyntaxKind.AssertExpectation => "VerifyExpectation",
        SyntaxKind.FunctionDeclaration => "FunctionDecl",
        SyntaxKind.ShapeDeclaration => "ShapeDecl",
        SyntaxKind.EntityDeclaration => "EntityDecl",
        SyntaxKind.UnionDeclaration => "UnionDecl",
        SyntaxKind.ErrorDeclaration => "ErrorDecl",
        SyntaxKind.EnumDeclaration => "EnumDecl",
        SyntaxKind.TypeAliasDeclaration => "TypeAliasDecl",
        SyntaxKind.TraitDeclaration => "TraitDecl",
        SyntaxKind.TagDeclaration => "TagDecl",
        SyntaxKind.ProjectionDeclaration => "ProjectionDecl",
        SyntaxKind.ConstDeclaration => "ConstDecl",
        SyntaxKind.ExampleBlock => "ExampleBlock",
        SyntaxKind.TransitionsBlock => "TransitionsBlock",
        SyntaxKind.Transition or SyntaxKind.Fact => "TransitionEntry",
        SyntaxKind.TransitionArrow or SyntaxKind.TransitionClauses => "TransitionArrow",
        SyntaxKind.FactGroup => "HandlesGroup",
        SyntaxKind.NeverClaim => "NeverTransitionEntry",
        SyntaxKind.VerifyBlock => "VerifyBlock",
        SyntaxKind.VerifyForallBlock => "ForallBlock",
        SyntaxKind.ForallBinding => "ForallBinding",
        SyntaxKind.ImplementBlock => "ImplementBlock",
        SyntaxKind.FieldAliasMapping => "FieldAliasMapping",
        SyntaxKind.WhenHandler => "WhenHandler",
        SyntaxKind.FieldDeclaration => "FieldDecl",
        SyntaxKind.Parameter => "ParamDecl",
        SyntaxKind.UnionVariant => "UnionVariant",
        SyntaxKind.EnumMember => "EnumMember",
        SyntaxKind.Import => "ImportDecl",
        SyntaxKind.Module => "ParsedModule",
        _ => node.Kind.ToString(),
    };
}

/// <summary>Compares two nodes by the construct they were bound from, so a node read through two bindings of one
/// module keys one entry.</summary>
internal sealed class SameSyntax : IEqualityComparer<BoundNode>
{
    public static readonly SameSyntax Instance = new();

    public bool Equals(BoundNode? x, BoundNode? y) => ReferenceEquals(IdentityOf(x), IdentityOf(y));

    public int GetHashCode(BoundNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(IdentityOf(obj));

    // Every synthesized construct has the same syntax, so each is only itself.
    private static object? IdentityOf(BoundNode? node) =>
        ReferenceEquals(node?.Syntax, Synthesis.NoSyntax) ? node : node?.Syntax;
}

/// <summary>A type as written, with the type it denotes at its position. <see cref="Type"/> is null when
/// the name resolves to nothing.</summary>
internal sealed record BoundTypeRef(SyntaxNode Syntax, BoundType? Type) : BoundNode(Syntax)
{
    public TypeReferenceSyntax? WrittenSyntax => Synthesized ? null : SyntaxView.Of(Syntax) as TypeReferenceSyntax;

    public WrittenType WrittenType => WrittenSyntax is { } syntax
        ? WrittenType.Of(syntax)
        : WrittenType.Of(Type?.Name ?? TypeName.Simple(""), Location);

    public string Spelling => WrittenSyntax is { } syntax ? syntax.Format() : Type?.Name.Format() ?? "";

    /// <summary>The name the type is written with, without its type arguments.</summary>
    public string Head => WrittenSyntax is { } syntax ? syntax.Name ?? "" : Type?.Name.Head ?? "";

    /// <summary>The name that a lookup by name takes for this type: <see cref="Head"/>, or
    /// <see cref="ModuleAnalysis.ParameterTypeName"/> for a type parameter.</summary>
    public string LookupName(ModuleAnalysis analysis) =>
        (WrittenSyntax is { } syntax ? analysis.IsTypeParameter(syntax) : Type?.Identity is BoundTypeIdentity.TypeParameter)
            ? ModuleAnalysis.ParameterTypeName(Head)
            : Head;

    /// <summary>The number of type arguments the type is written with.</summary>
    public int Arity => WrittenSyntax is { } syntax ? syntax.TypeArgs.Count : Type?.TypeArguments.Count ?? 0;

    /// <summary>The written type arguments, in order, each with the type the bound type gives it.</summary>
    public ImmutableArray<BoundTypeRef> Arguments => WrittenSyntax is { } syntax
        ? [
            .. syntax.TypeArgs.Select((argument, index) => new BoundTypeRef(
                argument.Node, Type is { } bound && bound.TypeArguments.Count == syntax.TypeArgs.Count ? bound.TypeArguments[index] : null)),
        ]
        : [.. (Type?.TypeArguments ?? []).Select(arg => new BoundTypeRef(Synthesis.NoSyntax, arg) { Synthesized = true, SynthesizedAt = Location })];

    /// <summary>The name of the case the type is where a union lists it.</summary>
    public string CaseName => WrittenSyntax is { } syntax
        ? syntax.UnqualifiedName()
        : Type is { } bound ? UnionCases.NameOf(bound.Name) : "";

    /// <summary>The type's spelling as a <see cref="Analysis.TypeName"/>: its written spelling, or its bound type's
    /// name when synthesized.</summary>
    public TypeName TypeName => WrittenSyntax is { } syntax
        ? TypeName.Of(syntax)
        : Type?.Name ?? TypeName.Simple("");

    /// <summary>This type as a <see cref="ScopeType"/>: its written type node, or its bound type when synthesized;
    /// null for a synthesized type with no bound type.</summary>
    public ScopeType? AsScopeType => WrittenSyntax is { } syntax
        ? ScopeType.Of(syntax)
        : Type is { } bound ? ScopeType.Of(bound) : null;

    /// <summary>The type this reference binds to in <paramref name="analysis"/>: its <see cref="Type"/> when
    /// synthesized, else bound from its written type.</summary>
    public BoundType? Bind(ModuleAnalysis analysis) =>
        WrittenSyntax is { } syntax ? analysis.BindType(syntax) : Type;

    /// <summary>The type this reference binds to where <paramref name="moduleName"/> reads it, or its
    /// <see cref="Type"/> when synthesized.</summary>
    public BoundType? BindIn(ModuleAnalysis analysis, string? moduleName) =>
        WrittenSyntax is { } syntax ? analysis.BindTypeIn(syntax, moduleName) : Type;

    /// <summary>The resolved base type name of this reference in <paramref name="analysis"/>.</summary>
    public string BaseTypeName(ModuleAnalysis analysis) =>
        WrittenSyntax is { } syntax
            ? analysis.BaseTypeName(syntax)
            : Type is { } bound ? analysis.BaseTypeName(bound) : "";

    /// <summary>The members a predicate over this type reads by name, each at its type.</summary>
    public IReadOnlyDictionary<string, ScopeType> PredicateFieldTypes(ModuleAnalysis analysis) =>
        SubjectMemberBindings.FieldTypes(WrittenType, analysis);

    /// <summary>Whether this type reference and <paramref name="other"/> spell the same type structure.</summary>
    public bool StructurallyEquals(BoundTypeRef other) => TypeName.Equals(other.TypeName);

    /// <summary>Every name the written type mentions: its head and, in order, the names of its type arguments.</summary>
    public IEnumerable<string> WrittenNames => WrittenSyntax is { } syntax
        ? NamesOf(syntax)
        : Type is { } bound ? BoundNamesOf(bound) : [];

    private static IEnumerable<string> NamesOf(TypeReferenceSyntax type) => [type.Name ?? "", .. type.TypeArgs.SelectMany(NamesOf)];

    private static IEnumerable<string> BoundNamesOf(BoundType type) => [type.Name.Head, .. type.TypeArguments.SelectMany(BoundNamesOf)];
}

/// <summary>A tag application such as <c>@Sensitive(reason: "pii")</c>.</summary>
internal sealed record BoundTag(SyntaxNode Syntax, string Name, ImmutableArray<BoundFieldInit> Arguments) : BoundNode(Syntax)
{
    internal string Site => TagBindings.Site(Syntax, Name);
}

/// <summary>What a name resolves to. The binder decides it once; a consumer reads it and never resolves
/// the name again.</summary>
internal abstract record BoundSymbol(string Name);

internal sealed record BoundParameterSymbol(string Name) : BoundSymbol(Name);

internal sealed record BoundLocalSymbol(string Name, LetStatementSyntax Declaration) : BoundSymbol(Name);

internal sealed record BoundLambdaParameterSymbol(string Name, LambdaExpressionSyntax Lambda, int Index) : BoundSymbol(Name);

internal sealed record BoundPatternBinderSymbol(string Name, SyntaxNode Binder) : BoundSymbol(Name);

internal sealed record BoundForallBinderSymbol(string Name, ForallBindingSyntax Binding) : BoundSymbol(Name);

/// <summary>A field of the declaration a check or transition belongs to, written bare or as <c>self.Field</c>.</summary>
internal sealed record BoundFieldSymbol(string Name) : BoundSymbol(Name);

internal sealed record BoundCapabilitySymbol(string Name) : BoundSymbol(Name);

/// <summary>A top-level declaration: a function, a type, or another declaration of <see cref="Module"/>.</summary>
internal sealed record BoundDeclarationSymbol(string Module, string Name) : BoundSymbol(Name);

/// <summary>A case of a union, an error, or an enum.</summary>
internal sealed record BoundVariantSymbol(BoundType Owner, string Name) : BoundSymbol(Name);

internal sealed record BoundExampleSymbol(BoundType Owner, string Name) : BoundSymbol(Name);

internal sealed record BoundMemberSymbol(BoundType? Owner, string Name, BoundType? ExampleOwner) : BoundSymbol(Name);

/// <summary>A transition that a row calls. <see cref="Index"/> is its index in the block, or in the transitions a
/// decorating block takes over; null when the inputs select none.</summary>
internal sealed record BoundTransitionSymbol(BoundType? Owner, string Name, int? Index) : BoundSymbol(Name);

/// <summary>A built-in operation, such as an intrinsic member or a built-in constructor.</summary>
internal sealed record BoundIntrinsicSymbol(string Name) : BoundSymbol(Name);

/// <summary>The implicit conversion a value takes to fill the slot it is in.</summary>
internal abstract record BoundConversionKind
{
    private BoundConversionKind() { }

    internal sealed record Widen(string From, string To) : BoundConversionKind;

    internal sealed record ToBase(int Hops) : BoundConversionKind;

    internal sealed record ToAlias(int Hops) : BoundConversionKind;

    internal sealed record ToTrait(BoundType Trait) : BoundConversionKind;

    internal sealed record ToCase(BoundType Union, string Case) : BoundConversionKind;

    internal sealed record Path(BoundConversionKind First, BoundConversionKind Then) : BoundConversionKind;

    /// <summary>A container holds its values at the slot's types: each stored element, entry or payload converts to
    /// the type the slot gives it, layer by layer.</summary>
    internal sealed record Contents : BoundConversionKind;
}

/// <summary>An alias a value enters at a <see cref="BoundLanding"/>, so its checks run there.</summary>
internal sealed record BoundLandingAlias(string Module, string Alias);
