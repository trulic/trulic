using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// <c>ExpressionEmitter.AliasChain</c>'s termination contract.
/// <para>
/// The walk stops on a name it has already visited, which bounds the WALK.
/// If it appended the repeat before stopping, a malformed
/// <c>type A: B; type B: A</c> would yield <c>[A, B, A]</c>. That is not a chain
/// to a terminal: its last element is the head. <c>EmitCoerced</c> consumes
/// exactly that element (<c>chain[^1]</c>) and re-enters itself with it, so
/// the bounded walk would feed an UNBOUNDED recursion — a StackOverflowException,
/// which .NET makes uncatchable, killing the source generator, the CLI or the
/// language server outright.
/// </para>
/// <para>
/// A StackOverflow cannot be observed from inside the process it kills, so the
/// pin is the walk's own contract instead: <b>no element repeats</b>. The
/// contract is necessary, not sufficient: a three-alias cycle's terminal starts
/// a rotated chain and still recurses, so analysis refuses every cycle
/// (TRULIC2127, <c>AliasCycleTests</c>) before emit.
/// </para>
/// </summary>
public class AliasChainTerminationTests
{
    private static TypeRef T(string name) => TypeRef.Simple(name);

    [Fact]
    public void TwoAliasCycle_YieldsNoRepeatedElement()
    {
        var bases = new Dictionary<string, TypeRef>(StringComparer.Ordinal)
        {
            ["A"] = T("B"),
            ["B"] = T("A"),
        };

        var chain = ExpressionEmitter.AliasChain(T("A"), bases);

        Assert.Equal(["A", "B"], chain.Select(t => t.Name).ToArray());
    }

    [Fact]
    public void SelfAlias_YieldsTheHeadAlone()
    {
        var bases = new Dictionary<string, TypeRef>(StringComparer.Ordinal)
        {
            ["A"] = T("A"),
        };

        Assert.Equal(["A"], ExpressionEmitter.AliasChain(T("A"), bases).Select(t => t.Name).ToArray());
    }

    [Fact]
    public void LongerCycle_StopsBeforeRepeating()
    {
        var bases = new Dictionary<string, TypeRef>(StringComparer.Ordinal)
        {
            ["A"] = T("B"),
            ["B"] = T("C"),
            ["C"] = T("A"),
        };

        Assert.Equal(
            ["A", "B", "C"],
            ExpressionEmitter.AliasChain(T("A"), bases).Select(t => t.Name).ToArray());
    }

    [Fact]
    public void AcyclicChain_StillEndsAtItsTerminal()
    {
        // The silence half: the walk must not shorten a legitimate chain, whose
        // terminal is exactly what EmitCoerced recurses on.
        var bases = new Dictionary<string, TypeRef>(StringComparer.Ordinal)
        {
            ["Flag"] = T("Bit"),
            ["Bit"] = T("Boolean"),
        };

        Assert.Equal(
            ["Flag", "Bit", "Boolean"],
            ExpressionEmitter.AliasChain(T("Flag"), bases).Select(t => t.Name).ToArray());
    }

    [Fact]
    public void EveryChain_HasDistinctElements()
    {
        // The property the consumer actually needs, over both shapes at once —
        // a chain whose terminal repeats an earlier hop is one EmitCoerced
        // cannot recurse on without diverging.
        foreach (var bases in new[]
        {
            new Dictionary<string, TypeRef>(StringComparer.Ordinal) { ["A"] = T("B"), ["B"] = T("A") },
            new Dictionary<string, TypeRef>(StringComparer.Ordinal) { ["A"] = T("A") },
            new Dictionary<string, TypeRef>(StringComparer.Ordinal)
            {
                ["A"] = T("B"), ["B"] = T("C"), ["C"] = T("B"),
            },
        })
        {
            foreach (var head in bases.Keys)
            {
                var names = ExpressionEmitter.AliasChain(T(head), bases).Select(t => t.Name).ToList();
                Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
            }
        }
    }
}
