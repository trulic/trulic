using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal abstract record Symbol
{
    private Symbol() { }

    internal sealed record Parameter(string Name) : Symbol;

    internal sealed record Let(string Name, LetStatement Statement) : Symbol;

    internal sealed record LambdaParam(string Name, LambdaExpr Lambda) : Symbol;

    internal sealed record ArmBinder(string Name, AstNode Binder) : Symbol;

    internal sealed record ForallBinder(string Name, ForallBinding Binding) : Symbol;

    internal sealed record Field(string Name) : Symbol;

    internal sealed record Capability(string Name) : Symbol;

    internal sealed record Declaration(string Module, string Name) : Symbol;

    internal sealed record Variant(BoundType Owner, string Name) : Symbol;

    internal sealed record Example(BoundType Owner, string Name) : Symbol;

    internal sealed record Member(BoundType? Owner, string Name) : Symbol
    {
        public BoundType? ExampleOwner { get; init; }
    }

    internal sealed record Transition(BoundType? Owner, string Name) : Symbol;

    internal sealed record BuiltIn(string Name) : Symbol;
}
