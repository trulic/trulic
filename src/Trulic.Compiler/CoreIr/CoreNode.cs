using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CoreIr;

/// <summary>The source span a lowered node comes from, so a branch site or a counterexample points at what the author
/// wrote.</summary>
internal readonly record struct CoreOrigin(SourceLocation Location, SourceLocation? End)
{
    public static CoreOrigin Of(BoundNode node) => new(node.Location, node.End);

    public static CoreOrigin Of(AstNode node) => new(node.Location, node.End);
}

/// <summary>A node of the lowered core IR: the explicit, construct-free form of a typed IR node that a C# emitter
/// and an SMT encoder both read without rebuilding a domain construct.</summary>
internal abstract record CoreNode(CoreOrigin Origin);

/// <summary>What introduced a <see cref="CoreLocal"/>.</summary>
internal enum CoreLocalKind
{
    Parameter,

    /// <summary>The state a transition reads, or the value an alias check reads.</summary>
    State,

    Let,

    PatternBinder,

    LambdaParameter,

    ForallBinder,

    /// <summary>The value a <c>match</c>, a <c>table</c> column or a fact dispatch tests.</summary>
    Scrutinee,

    /// <summary>A value the lowering names, such as the state a decorated transition moves to.</summary>
    Temporary,
}

/// <summary>A local of one lowered body. <see cref="Id"/> is unique within the body or operation that declares it,
/// so a shadowing <c>let</c>, a pattern binder, a lambda parameter and a synthetic scrutinee never share a name.
/// <see cref="Declared"/> is where the source declares it, or null for a local the lowering names.</summary>
internal sealed record CoreLocal(int Id, string SourceName, BoundType? Type, CoreLocalKind Kind, SourceLocation? Declared = null)
{
    public override string ToString() => $"{SourceName}#{Id}";
}
