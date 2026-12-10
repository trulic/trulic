using System.Collections.Immutable;
using Trulic.Compiler.Analysis;

namespace Trulic.Compiler.CoreIr;

/// <summary>A test a branch makes of the values it reads. A test reads values only through the access nodes
/// (<see cref="CorePayload"/>, <see cref="CoreOptionValue"/>, <see cref="CoreResultValue"/>, <see cref="CoreResultError"/>,
/// <see cref="CoreNarrowed"/>, <see cref="CoreMember"/>, a built-in member read as a <see cref="CoreIntrinsicCall"/>) an outer
/// test makes safe to read.</summary>
internal abstract record CoreTest(CoreOrigin Origin) : CoreNode(Origin);

/// <summary>A test every value passes: a wildcard or a binder.</summary>
internal sealed record CoreTrue(CoreOrigin Origin) : CoreTest(Origin);

/// <summary>Every test holds, checked in order, so a later test may read what an earlier one establishes.</summary>
internal sealed record CoreAll(CoreOrigin Origin, ImmutableArray<CoreTest> Tests) : CoreTest(Origin);

/// <summary><see cref="Value"/> is the case <see cref="Case"/> of the union or error <see cref="Owner"/>.</summary>
internal sealed record CoreCaseTest(CoreOrigin Origin, CoreExpr Value, BoundType? Owner, string Case) : CoreTest(Origin);

/// <summary><see cref="Value"/> is the member <see cref="Member"/> of the enum <see cref="Owner"/>.</summary>
internal sealed record CoreEnumTest(CoreOrigin Origin, CoreExpr Value, BoundType? Owner, string Member) : CoreTest(Origin);

/// <summary><see cref="Value"/> is an option that holds a value (<see cref="IsSome"/>) or none.</summary>
internal sealed record CoreOptionTest(CoreOrigin Origin, CoreExpr Value, bool IsSome) : CoreTest(Origin);

/// <summary><see cref="Value"/> is a result that is an error (<see cref="IsError"/>) or ok.</summary>
internal sealed record CoreResultTest(CoreOrigin Origin, CoreExpr Value, bool IsError) : CoreTest(Origin);

/// <summary><see cref="Value"/> equals <see cref="Expected"/>: a literal or constant pattern.</summary>
internal sealed record CoreEqualsTest(CoreOrigin Origin, CoreExpr Value, CoreExpr Expected) : CoreTest(Origin);

/// <summary><see cref="Value"/> compares so with <see cref="Operand"/>, such as <c>&gt;= 18</c>.</summary>
internal sealed record CoreCompareTest(CoreOrigin Origin, CoreExpr Value, CoreBinaryOperator Operator, CoreExpr Operand, CoreNumericMode Mode)
    : CoreTest(Origin);

/// <summary><see cref="Value"/> is a value of <see cref="CaseType"/>, a case of a type union or a trait.</summary>
internal sealed record CoreTypeCaseTest(CoreOrigin Origin, CoreExpr Value, BoundType? CaseType) : CoreTest(Origin);
