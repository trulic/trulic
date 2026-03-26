namespace Trulic.Compiler.Ast;

// ---------------------------------------------------------------------------
// Literals
// ---------------------------------------------------------------------------

public enum LiteralKind { String, Integer, Decimal, Boolean, None, HexByte }

public record LiteralExpr(
    LiteralKind Kind,
    string RawValue,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Physical unit literals (v0.3)
// ---------------------------------------------------------------------------

/// <summary>A numeric literal with a unit suffix, e.g. 500.grams, 1.kg, 100.meters.</summary>
public record UnitLiteralExpr(
    string RawValue,
    string Unit,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Identifiers
// ---------------------------------------------------------------------------

public record IdentifierExpr(
    string Name,
    SourceLocation Location
) : AstNode(Location);

/// <summary>Dotted name such as OrderStatus.Draft or OrderError.InvalidPayment(...).</summary>
public record QualifiedIdentifierExpr(
    IReadOnlyList<string> Parts,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Operators
// ---------------------------------------------------------------------------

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

// ---------------------------------------------------------------------------
// Calls and member access
// ---------------------------------------------------------------------------

public record CallExpr(
    AstNode Target,
    IReadOnlyList<AstNode> Arguments,
    SourceLocation Location
) : AstNode(Location);

public record MemberAccessExpr(
    AstNode Object,
    string MemberName,
    SourceLocation Location
) : AstNode(Location);

public record IndexExpr(
    AstNode Collection,
    AstNode Index,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// With-expression (immutable update)
// ---------------------------------------------------------------------------

/// <summary>A single field assignment inside a with-expression or construct.</summary>
public record FieldAssignment(
    IReadOnlyList<string> Path,
    AstNode Value,
    SourceLocation Location
) : AstNode(Location);

/// <summary>A path segment that may include an index expression, e.g. Items[0] or Items[idx].</summary>
public record PathSegment(
    string FieldName,
    AstNode? Index,
    SourceLocation Location
) : AstNode(Location);

/// <summary>Field assignment with indexed path segments for deep path indexers (v0.3).</summary>
public record IndexedFieldAssignment(
    IReadOnlyList<PathSegment> Segments,
    AstNode Value,
    SourceLocation Location
) : AstNode(Location);

/// <summary>Immutable update: expr with { field: value, ... }.
/// Assignments can be FieldAssignment or IndexedFieldAssignment nodes.</summary>
public record WithExpr(
    AstNode Base,
    IReadOnlyList<AstNode> Assignments,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Match expression
// ---------------------------------------------------------------------------

public record MatchExpr(
    AstNode Subject,
    IReadOnlyList<MatchArm> Arms,
    SourceLocation Location
) : AstNode(Location);

public record MatchArm(
    AstNode Pattern,
    AstNode? Guard,
    AstNode Body,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Decision table
// ---------------------------------------------------------------------------

public record TableExpr(
    IReadOnlyList<IdentifierExpr> InputVars,
    IReadOnlyList<TableRow> Rows,
    SourceLocation Location
) : AstNode(Location);

public record TableRow(
    IReadOnlyList<AstNode> Patterns,
    AstNode Result,
    SourceLocation Location
) : AstNode(Location);

/// <summary>A comparison predicate in a decision table row, e.g. > 10.00, &lt;= 50.kg.</summary>
public record ComparisonPattern(
    string Operator,
    AstNode Value,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Construction
// ---------------------------------------------------------------------------

/// <summary>Type construction: Page&lt;Product&gt; { Items: ..., PageNumber: 1 }.</summary>
public record ConstructExpr(
    TypeRef Type,
    IReadOnlyList<FieldAssignment> Assignments,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Option helpers
// ---------------------------------------------------------------------------

public record SomeExpr(
    AstNode Value,
    SourceLocation Location
) : AstNode(Location);

public record NoneExpr(SourceLocation Location) : AstNode(Location);

// ---------------------------------------------------------------------------
// Control flow
// ---------------------------------------------------------------------------

public record IfExpr(
    AstNode Condition,
    AstNode ThenBranch,
    AstNode ElseBranch,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Collections
// ---------------------------------------------------------------------------

public record ListExpr(
    IReadOnlyList<AstNode> Elements,
    SourceLocation Location
) : AstNode(Location);

// ---------------------------------------------------------------------------
// Division with rounding
// ---------------------------------------------------------------------------

/// <summary>
/// Rounded division: left / right rounded Mode to DecimalPlaces.
/// Example: totalBill / guestCount rounded HalfUp to 2.
/// </summary>
public record RoundedDivisionExpr(
    AstNode Left,
    AstNode Right,
    string RoundingMode,
    int DecimalPlaces,
    SourceLocation Location
) : AstNode(Location);
