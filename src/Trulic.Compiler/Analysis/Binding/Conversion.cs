using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal abstract record Conversion
{
    private Conversion() { }

    internal sealed record None : Conversion
    {
        public static readonly None Instance = new();
    }

    internal sealed record Widen(string From, string To) : Conversion;

    internal sealed record ToBase(int Hops) : Conversion;

    internal sealed record ToAlias(int Hops) : Conversion;

    internal sealed record ToTrait(BoundType Trait) : Conversion;

    internal sealed record ToCase(BoundType Union, string Case) : Conversion;

    internal sealed record Path(Conversion First, Conversion Then) : Conversion;
}
