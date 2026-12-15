using System.Collections.Generic;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal sealed record BranchJoin(
    bool Agrees, BoundType? Type, bool Unknown, IReadOnlyList<(SyntaxView Leaf, BoundType Type)> Results)
{
    public bool RefusedSiblings { get; init; }

    public IReadOnlyList<BoundType> Traits { get; init; } = [];

    public IReadOnlyList<BoundType> Unions { get; init; } = [];
}

internal sealed record BranchDisagreement(
    SyntaxView Branch, SyntaxView Result, BoundType Earlier, BoundType Other, ConversionLattice.Mismatch? Mismatch,
    string? BuiltInReason = null)
{
    public IReadOnlyList<BoundType> Traits { get; init; } = [];

    public IReadOnlyList<BoundType> Unions { get; init; } = [];
}
