using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Ast;

public record ModuleDecl(
    string Name,
    IReadOnlyList<ImportDecl> Imports,
    IReadOnlyList<AstNode> Declarations,
    RationaleBlock? Rationale,
    SourceLocation Location,
    bool IsExtern = false
) : AstNode(Location)
{
    public IReadOnlyList<string> ImplPaths { get; init; } = Array.Empty<string>();

    /// <summary>The lossless tree of the same parse, when this module came from the parser.</summary>
    internal SyntaxTree? SyntaxTree { get; set; }

    public virtual bool Equals(ModuleDecl? other) =>
        ReferenceEquals(this, other)
        || (other is not null
            && base.Equals(other)
            && EqualityComparer<string>.Default.Equals(Name, other.Name)
            && EqualityComparer<IReadOnlyList<ImportDecl>>.Default.Equals(Imports, other.Imports)
            && EqualityComparer<IReadOnlyList<AstNode>>.Default.Equals(Declarations, other.Declarations)
            && EqualityComparer<RationaleBlock?>.Default.Equals(Rationale, other.Rationale)
            && IsExtern == other.IsExtern
            && EqualityComparer<IReadOnlyList<string>>.Default.Equals(ImplPaths, other.ImplPaths));

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = base.GetHashCode();
            hash = (hash * -1521134295) + (Name is null ? 0 : EqualityComparer<string>.Default.GetHashCode(Name));
            hash = (hash * -1521134295) + (Imports is null ? 0 : EqualityComparer<IReadOnlyList<ImportDecl>>.Default.GetHashCode(Imports));
            hash = (hash * -1521134295) + (Declarations is null ? 0 : EqualityComparer<IReadOnlyList<AstNode>>.Default.GetHashCode(Declarations));
            hash = (hash * -1521134295) + (Rationale is null ? 0 : EqualityComparer<RationaleBlock>.Default.GetHashCode(Rationale));
            hash = (hash * -1521134295) + IsExtern.GetHashCode();
            hash = (hash * -1521134295) + (ImplPaths is null ? 0 : EqualityComparer<IReadOnlyList<string>>.Default.GetHashCode(ImplPaths));
            return hash;
        }
    }
}

public record ImportDecl(
    string ModulePath,
    string? Alias,
    IReadOnlyList<string> TypeList,
    SourceLocation Location
) : AstNode(Location);

public record RationaleBlock(
    string Text,
    SourceLocation Location
) : AstNode(Location);

public record TypeAliasDecl(
    string Name,
    TypeRef BaseType,
    IReadOnlyList<CheckClause> Checks,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    public Visibility Visibility { get; init; } = Visibility.Public;

    public IReadOnlyList<VerifyBlock> VerifyBlocks { get; init; } = Array.Empty<VerifyBlock>();
}

public record ShapeDecl(
    string Name,
    IReadOnlyList<string> TypeParams,
    IReadOnlyList<TypeRef> TraitImpls,
    IReadOnlyList<FieldDecl> Fields,
    IReadOnlyList<CheckClause> Checks,
    TransitionsBlock? Transitions,
    IReadOnlyList<ExampleBlock> Examples,
    IReadOnlyList<TagApplication> Tags,
    IReadOnlyList<ImplementBlock> ImplementBlocks,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    public Visibility Visibility { get; init; } = Visibility.Public;
}

public record EntityDecl(
    string Name,
    IReadOnlyList<string> TypeParams,
    IReadOnlyList<TypeRef> TraitImpls,
    IReadOnlyList<FieldDecl> Fields,
    IReadOnlyList<CheckClause> Checks,
    TransitionsBlock? Transitions,
    IReadOnlyList<ExampleBlock> Examples,
    IReadOnlyList<TagApplication> Tags,
    IReadOnlyList<ImplementBlock> ImplementBlocks,
    IReadOnlyList<string>? ExplicitIdentityFields,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    public Visibility Visibility { get; init; } = Visibility.Public;
}

public record UnionDecl(
    string Name,
    IReadOnlyList<string> TypeParams,
    IReadOnlyList<UnionVariant> Variants,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    public Visibility Visibility { get; init; } = Visibility.Public;

    public IReadOnlyList<TypeRef> TypeCases { get; init; } = [];

    public TransitionsBlock? Transitions { get; init; }
}

public record UnionVariant(
    string Name,
    IReadOnlyList<FieldDecl> Fields,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location);

public record ErrorDecl(
    string Name,
    IReadOnlyList<UnionVariant> Variants,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    public Visibility Visibility { get; init; } = Visibility.Public;
}

public record EnumDecl(
    string Name,
    IReadOnlyList<EnumMember> Members,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    public Visibility Visibility { get; init; } = Visibility.Public;

    public IReadOnlyList<UnionVariant> Variants =>
        Members
            .Select(m => new UnionVariant(m.Name, Array.Empty<FieldDecl>(), m.Doc, m.Location) { End = m.End })
            .ToList();

    public const long MaxDiscriminant = int.MaxValue;

    public IReadOnlyList<(EnumMember Member, long Value)> EffectiveDiscriminants()
    {
        var result = new List<(EnumMember, long)>(Members.Count);
        long next = 0;
        foreach (var member in Members)
        {
            var value = member.Discriminant ?? next;
            next = value + 1;
            result.Add((member, value));
        }
        return result;
    }
}

public record EnumMember(
    string Name,
    long? Discriminant,
    string? Alias,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    public string WireString => Alias ?? Name;
}

public record TraitDecl(
    string Name,
    IReadOnlyList<FieldDecl> Fields,
    DocComment? Doc,
    SourceLocation Location
) : AstNode(Location)
{
    public Visibility Visibility { get; init; } = Visibility.Public;
}

public record FieldDecl(
    string Name,
    TypeRef Type,
    IReadOnlyList<TagApplication> Tags,
    DocComment? Doc,
    AstNode? Default,
    SourceLocation Location
) : AstNode(Location);

public record ParamDecl(
    string Name,
    TypeRef Type,
    IReadOnlyList<TagApplication> Tags,
    SourceLocation Location
) : AstNode(Location)
{
    internal SourceLocation? NameEnd { get; init; }
}

public record FunctionDecl(
    FunctionKind Kind,
    string Name,
    IReadOnlyList<ParamDecl> Params,
    TypeRef ReturnType,
    TypeRef? Rejects,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<CheckClause> Checks,
    IReadOnlyList<VerifyBlock> VerifyBlocks,
    Block? Body,
    DocComment? Doc,
    IReadOnlyList<string> Fulfills,
    SourceLocation Location
) : AstNode(Location)
{
    public IReadOnlyList<ForallBlock> ForallBlocks { get; init; } = Array.Empty<ForallBlock>();

    public IReadOnlyList<TypeRef> MoreRejects { get; init; } = Array.Empty<TypeRef>();

    internal IEnumerable<TypeRef> RejectsChannels =>
        Rejects is null ? Array.Empty<TypeRef>() : MoreRejects.Prepend(Rejects);

    internal SourceLocation? RejectsClauseLocation { get; init; }
    internal SourceLocation? CapabilitiesClauseLocation { get; init; }
    internal SourceLocation? FulfillsClauseLocation { get; init; }

    public string? Because { get; init; }

    internal SourceLocation? BecauseClauseLocation { get; init; }

    public IReadOnlyList<TagApplication> ReturnTags { get; init; } = Array.Empty<TagApplication>();

    public Visibility Visibility { get; init; } = Visibility.Public;
}

public record TagDecl(
    string Name,
    bool Propagates,
    IReadOnlyList<string> Blocks,
    IReadOnlyList<FieldDecl> Fields,
    SourceLocation Location
) : AstNode(Location);

public record TagApplication(
    string Name,
    IReadOnlyList<FieldAssignment> Args,
    SourceLocation Location
) : AstNode(Location);

public record TransitionsBlock(
    string? TargetField,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<TransitionEntry> Entries,
    IReadOnlyList<NeverTransitionEntry> Never,
    IReadOnlyList<VerifyBlock> VerifyBlocks,
    SourceLocation Location
) : AstNode(Location)
{
    public string? InitState { get; init; }

    internal SourceLocation? InitLocation { get; init; }

    public IReadOnlyList<FieldAssignment>? InitRecord { get; init; }

    public string? StartState => StartStateOf(null);

    internal AstNode? SeedValue() =>
        TargetField is { } governed
            ? InitRecord?.FirstOrDefault(a => a.Path.Count == 1 && a.Path[0] == governed)?.Value
            : null;

    public string? StartStateOf(Func<AstNode, string?>? entered) =>
        InitState ?? (SeedValue() is { } value ? entered?.Invoke(value) ?? SpelledCase(value) : null);

    internal static string? SpelledCase(AstNode value) => value switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr qualified => qualified.Parts[^1],
        CallExpr { Target: var callee and (IdentifierExpr or QualifiedIdentifierExpr) } => SpelledCase(callee),
        ConstructExpr { Type.Name: var name } => name.Substring(name.LastIndexOf('.') + 1),
        _ => null,
    };

    public bool WholeRecord { get; init; }

    public IReadOnlyList<HandlesGroup> Handles { get; init; } = [];

    public IReadOnlyList<ForallBlock> ForallBlocks { get; init; } = [];

    public bool Decorated { get; init; }

    public bool Decorating { get; init; }

    internal IReadOnlyList<string>? WrittenCapabilities { get; init; }

    public string? LentErrorUnion { get; init; }

    public string? LentErrorModule { get; init; }

    public TransitionEntry? EntryNamed(string name)
    {
        TransitionEntry? found = null;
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

    public TransitionEntry? EntryCalledBy(CallExpr call)
    {
        if (call.Target is not IdentifierExpr target)
            return null;
        var named = new List<TransitionEntry>();
        foreach (var entry in Entries)
            if (string.Equals(entry.Name, target.Name, StringComparison.Ordinal))
                named.Add(entry);
        if (named.Count <= 1)
            return named.Count == 1 ? named[0] : null;

        var positional = 0;
        foreach (var argument in call.Arguments)
            if (argument is not FieldAssignment)
                positional++;
        static int Least(TransitionEntry entry) => (entry.IsCreation ? 0 : 1) + entry.Params.Count;
        var exact = named.FindAll(entry => Least(entry) == positional);
        if (exact.Count > 0)
            return exact.Count == 1 ? exact[0] : null;
        var withCapabilities = named.FindAll(entry =>
            positional > Least(entry) && positional <= Least(entry) + Capabilities.Count);
        return withCapabilities.Count == 1 ? withCapabilities[0] : null;
    }
}

public record HandlesGroup(
    TypeRef Union,
    IReadOnlyList<TransitionEntry> Facts,
    SourceLocation Location
) : AstNode(Location);

public record TransitionEntry(
    string Name,
    IReadOnlyList<ParamDecl> Params,
    IReadOnlyList<TransitionArrow> Arrows,
    SourceLocation Location
) : AstNode(Location)
{
    public DocComment? Doc { get; init; }
    internal SourceLocation? OpeningBraceLocation { get; init; }

    public string? StatedRationale { get; init; }

    public bool EmptyParens { get; init; }

    public bool IsCreation => Arrows.Count > 0 && Arrows.All(a => a.FromInit);

    public AstNode? OtherwiseRejects { get; init; }

    public SourceLocation? OtherwiseLocation { get; init; }

    public TransitionArrow? Clauses { get; init; }

    public string? Binding { get; init; }

    public AstNode? HeadPattern { get; init; }

    public int? LentFrom { get; init; }

    /// <summary>On a decorating block's transition: how many of
    /// <see cref="TransitionEntry.Params"/>, from the first, are copies of
    /// the union's transition's parameters; the rest are the block's own.
    /// Set by <c>TransitionDecoration.Expand</c>.</summary>
    internal int LentParameters { get; init; }
}

public record TransitionArrow(
    IReadOnlyList<string> SourceVariants,
    AstNode? TargetVariant,
    IReadOnlyList<CheckClause> Checks,
    IReadOnlyList<FieldAssignment> WithUpdates,
    IReadOnlyList<string> Fulfills,
    SourceLocation Location
) : AstNode(Location)
{
    public bool WithTrailingComma { get; init; }

    public string? StatedRationale { get; init; }

    public IReadOnlyList<AstNode>? SourcePatterns { get; init; }

    public bool FromInit { get; init; }

    public bool FromAny { get; init; }

    public bool TargetOmitted { get; init; }

    public bool EmptyWith { get; init; }

    public bool IsUnchanged => TargetVariant is null;

    public AstNode? Guard { get; init; }

    public bool Inherited { get; init; }

    public bool ClauseCopy { get; init; }
}

public record NeverTransitionEntry(
    IReadOnlyList<string> SourceVariants,
    string TargetVariant,
    string? Because,
    SourceLocation Location
) : AstNode(Location)
{
    internal SourceLocation? HeaderLocation { get; init; }

    public bool Ever { get; init; }

    public bool FromInit { get; init; }

    public bool RetiredKeyword { get; init; }
}

public record ExampleBlock(
    string Name,
    IReadOnlyList<FieldAssignment> Assignments,
    SourceLocation Location
) : AstNode(Location)
{
    public DocComment? Doc { get; init; }

    public TypeRef? Type { get; init; }
}

public record VerifyBlock(
    string Name,
    IReadOnlyList<VerifyAssertion> Assertions,
    IReadOnlyList<string> Fulfills,
    SourceLocation Location
) : AstNode(Location)
{
    public DocComment? Doc { get; init; }
}

public record VerifyAssertion(
    IReadOnlyList<AstNode> Inputs,
    VerifyExpectation Expected,
    SourceLocation Location
) : AstNode(Location)
{
    public bool SubjectExplicit { get; init; }

    public bool StartsFromState { get; init; }

    public CallExpr? TransitionHead() =>
        Inputs.Count > 0 && Inputs[0] is CallExpr { Target: IdentifierExpr } call ? call : null;
}

public record VerifyExpectation(
    AstNode? EqualityValue,
    IReadOnlyList<VerifyPatternItem>? PatternItems,
    AstNode? RejectsValue,
    IReadOnlyList<AstNode>? EmitsValues,
    IReadOnlyList<TagApplication>? TaggedWith,
    SourceLocation Location
) : AstNode(Location)
{
    public string ComparisonOp { get; init; } = "==";

    public bool TrailingComma { get; init; }

    public bool NotTagged { get; init; }

    public bool SpelledIs { get; init; }
}

public record VerifyPatternItem(
    FieldAssignment? Field,
    AstNode? Predicate,
    SourceLocation Location
) : AstNode(Location)
{
    public bool ColonBound { get; init; }

    public IReadOnlyList<string>? BoundPath { get; init; }

    internal IReadOnlyList<NameSpan>? BoundPathSpans { get; init; }
}

public record ForallBlock(
    string Name,
    IReadOnlyList<ForallBinding> Bindings,
    AstNode? Where,
    IReadOnlyList<VerifyAssertion> Assertions,
    IReadOnlyList<string> Fulfills,
    SourceLocation Location
) : AstNode(Location)
{
    internal SourceLocation? OpeningBraceLocation { get; init; }
}

public record ForallBinding(
    string Name,
    TypeRef? Type,
    SourceLocation Location
) : AstNode(Location)
{
    internal SourceLocation? NameEnd { get; init; }
}

public record CheckClause(
    string? Label,
    AstNode Condition,
    AstNode RejectsExpr,
    string? Because,
    SourceLocation Location
) : AstNode(Location);

public record ImplementBlock(
    string TraitName,
    IReadOnlyList<FieldAliasMapping> Mappings,
    SourceLocation Location
) : AstNode(Location);

public record FieldAliasMapping(
    string TraitField,
    IReadOnlyList<string> SourcePath,
    SourceLocation Location
) : AstNode(Location);

public record ProjectionDecl(
    string Name,
    TypeRef EventUnion,
    TypeRef? Rejects,
    Block InitBlock,
    IReadOnlyList<WhenHandler> Handlers,
    IReadOnlyList<VerifyBlock> VerifyBlocks,
    SourceLocation Location
) : AstNode(Location);

public record WhenHandler(
    string EventVariantName,
    string BindingName,
    Block Body,
    SourceLocation Location
) : AstNode(Location);
