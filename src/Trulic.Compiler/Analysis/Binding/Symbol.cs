using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal abstract record Symbol
{
    private Symbol() { }

    internal sealed record Parameter(string Name) : Symbol;

    internal sealed record Let(string Name, LetStatementSyntax Statement) : Symbol;

    internal sealed record LambdaParam(string Name, LambdaExpressionSyntax Lambda, int Index) : Symbol;

    internal sealed record ArmBinder(string Name, SyntaxNode Binder) : Symbol;

    internal sealed record ForallBinder(string Name, ForallBindingSyntax Binding) : Symbol;

    internal sealed record Field(string Name) : Symbol;

    internal sealed record Capability(string Name) : Symbol;

    internal sealed record Declaration(string Module, string Name) : Symbol;

    internal sealed record Variant(BoundType Owner, string Name) : Symbol;

    internal sealed record Example(BoundType Owner, string Name) : Symbol;

    internal sealed record Member(BoundType? Owner, string Name) : Symbol
    {
        public BoundType? ExampleOwner { get; init; }
    }

    /// <param name="Index">The index of the transition in its block, or in the transitions a decorating block takes over.
    /// Null when the inputs select none.</param>
    internal sealed record Transition(BoundType? Owner, string Name, int? Index) : Symbol;

    internal sealed record BuiltIn(string Name) : Symbol;
}
