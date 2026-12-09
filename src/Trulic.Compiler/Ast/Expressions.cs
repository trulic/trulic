namespace Trulic.Compiler.Ast;

public enum LiteralKind { String, Integer, Decimal, Boolean, None, HexByte }

public record LiteralExpr(
    LiteralKind Kind,
    string RawValue,
    SourceLocation Location
) : AstNode(Location);

public record IdentifierExpr(
    string Name,
    SourceLocation Location
) : AstNode(Location);

public record QualifiedIdentifierExpr(
    IReadOnlyList<string> Parts,
    SourceLocation Location
) : AstNode(Location)
{
    public IReadOnlyList<TypeRef> HeadTypeArguments { get; init; } = [];

    internal bool QualifiesABareName { get; init; }
    internal bool ReRootedOnTheSubjectUnion { get; init; }
    internal IReadOnlyList<NameSpan>? PartSpans { get; init; }

    internal NameSpan? PartSpan(int index) =>
        PartSpans is { } spans && index < spans.Count ? spans[index] : null;

    internal QualifiedIdentifierExpr Prefix(int count) =>
        new([.. Parts.Take(count)], Location) { PartSpans = PartSpans is { } spans ? [.. spans.Take(count)] : null };

    public string Spelling() => HeadTypeArguments.Count == 0
        ? string.Join(".", Parts)
        : string.Join(".", Parts.Take(Parts.Count - 1))
          + "<" + string.Join(", ", HeadTypeArguments.Select(argument => argument.Format())) + ">."
          + Parts[^1];
}

public record ItExpr(
    SourceLocation Location
) : AstNode(Location);

public record BinaryExpr(
    AstNode Left,
    string Operator,
    AstNode Right,
    SourceLocation Location
) : AstNode(Location);

public record UnaryExpr(
    string Operator,
    AstNode Operand,
    SourceLocation Location
) : AstNode(Location);

public record CallExpr(
    AstNode Target,
    IReadOnlyList<AstNode> Arguments,
    SourceLocation Location
) : AstNode(Location);

public record MemberAccessExpr(
    AstNode Object,
    string MemberName,
    SourceLocation Location
) : AstNode(Location)
{
    internal NameSpan? MemberSpan { get; init; }
}

public record IndexExpr(
    AstNode Collection,
    AstNode Index,
    SourceLocation Location
) : AstNode(Location);

public record FieldAssignment(
    IReadOnlyList<string> Path,
    AstNode Value,
    SourceLocation Location
) : AstNode(Location)
{
    internal IReadOnlyList<NameSpan>? PartSpans { get; init; }

    public AstNode? Key { get; init; }

    public bool IsMapEntry => Key is not null;
}

public record PathSegment(
    string FieldName,
    AstNode? Index,
    SourceLocation Location
) : AstNode(Location);

public record IndexedFieldAssignment(
    IReadOnlyList<PathSegment> Segments,
    AstNode Value,
    SourceLocation Location
) : AstNode(Location);

public record WithExpr(
    AstNode Base,
    IReadOnlyList<AstNode> Assignments,
    SourceLocation Location
) : AstNode(Location)
{
    public bool TrailingComma { get; init; }
}

public record MatchExpr(
    AstNode Subject,
    IReadOnlyList<MatchArm> Arms,
    SourceLocation Location
) : AstNode(Location)
{
    public bool SubjectIsBoolean { get; init; }

    public bool SubjectIsScalar { get; init; }

    internal object? CoverageDomain { get; init; }

    internal object? EmissionSubjectType { get; init; }

    internal int EmissionSubjectAliasHops { get; init; }

    public RejectionHandling? Handling { get; init; }
}

public sealed record RejectionHandling(
    TypeRef Success, TypeRef Errors, string? ErrorsModule, IReadOnlyList<string> Kinds)
{
    public int SuccessAliasHops { get; init; }

    public string? ErrorsNamespace { get; init; }

    public bool SubjectEmits { get; init; }

    public IReadOnlyList<RejectionHandling>? Owners { get; init; }

    public bool Equals(RejectionHandling? other) =>
        other is not null
        && Success == other.Success
        && Errors == other.Errors
        && string.Equals(ErrorsModule, other.ErrorsModule, System.StringComparison.Ordinal)
        && string.Equals(ErrorsNamespace, other.ErrorsNamespace, System.StringComparison.Ordinal)
        && System.Linq.Enumerable.SequenceEqual(Kinds, other.Kinds)
        && SuccessAliasHops == other.SuccessAliasHops
        && SubjectEmits == other.SubjectEmits
        && (Owners is null
            ? other.Owners is null
            : other.Owners is not null && System.Linq.Enumerable.SequenceEqual(Owners, other.Owners));

    public override int GetHashCode() =>
        unchecked((Success.GetHashCode() * 397) ^ Errors.GetHashCode() ^ Kinds.Count ^ (SubjectEmits ? 1 : 0));
}

public record MatchArm(
    AstNode Pattern,
    AstNode? Guard,
    AstNode Body,
    SourceLocation Location
) : AstNode(Location);

public record TableExpr(
    IReadOnlyList<AstNode> InputVars,
    IReadOnlyList<TableRow> Rows,
    SourceLocation Location
) : AstNode(Location)
{
    internal IReadOnlyList<object?>? EmissionColumnTypes { get; init; }

    internal IReadOnlyList<object?>? ColumnCoverageDomains { get; init; }
}

public record TableRow(
    IReadOnlyList<AstNode> Patterns,
    AstNode Result,
    SourceLocation Location
) : AstNode(Location);

public record ConstructExpr(
    TypeRef Type,
    IReadOnlyList<FieldAssignment> Assignments,
    SourceLocation Location
) : AstNode(Location)
{
    public bool TrailingComma { get; init; }

    public bool OptionAliasWrap { get; init; }

    public bool Bare { get; init; }

    internal IReadOnlyList<FieldAssignment>? WrittenAssignments { get; init; }

    internal bool FromPath { get; init; }

    internal bool HolderWrittenByTheRewrite { get; init; }
}

public record SomeExpr(
    AstNode Value,
    SourceLocation Location
) : AstNode(Location)
{
    public bool NoPayload { get; init; }
}

public record NoneExpr(SourceLocation Location) : AstNode(Location);

public record BindingPattern(
    AstNode Case,
    IdentifierExpr Name,
    SourceLocation Location
) : AstNode(Location);

public record TypeCasePattern(
    TypeRef Type,
    SourceLocation Location
) : AstNode(Location);

public record IfExpr(
    AstNode Condition,
    AstNode ThenBranch,
    AstNode ElseBranch,
    SourceLocation Location
) : AstNode(Location)
{
    public bool IsElseIf { get; init; }
}

public record ListExpr(
    IReadOnlyList<AstNode> Elements,
    SourceLocation Location
) : AstNode(Location)
{
    public bool TrailingComma { get; init; }
}

public record LambdaExpr(
    string Parameter,
    AstNode Body,
    SourceLocation Location
) : AstNode(Location);

public record RoundedExpr(
    AstNode Operand,
    string RoundingMode,
    int DecimalPlaces,
    SourceLocation Location,
    AstNode? Increment = null
) : AstNode(Location);
