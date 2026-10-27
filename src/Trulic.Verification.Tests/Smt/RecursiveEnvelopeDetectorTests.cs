using System.Linq;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Unit tests for <see cref="RecursiveEnvelopeDetector"/> (#399 case 2): the set
/// of shape / entity / union declarations that transitively contain themselves
/// through their field types. A declaration is recursive iff it lies on a
/// directed cycle in the type-reference graph — a self-loop, or membership in a
/// strongly-connected component of size &gt; 1. A declaration that merely
/// *points into* a cycle without the cycle pointing back is not recursive.
/// </summary>
public class RecursiveEnvelopeDetectorTests
{
    private static List<string> Recursive(string source) =>
        RecursiveEnvelopeDetector.Collect(TrulicParser.Parse(source))
            .OrderBy(n => n, System.StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void NoRecursion_EmptySet()
    {
        Assert.Empty(Recursive("""
            module Test.Acyclic

            shape Leaf { Value: Integer }
            shape Wrapper { Inner: Option<Leaf> }
            """));
    }

    [Fact]
    public void SelfLoop_IsRecursive()
    {
        Assert.Equal(["Node"], Recursive("""
            module Test.Self

            shape Node { Next: Option<Node> }
            """));
    }

    [Fact]
    public void ConcreteRecursionGeneric_IsRecursive()
    {
        // Thing<T> refers to itself through Option<Thing<Integer>> — a self-loop
        // at a concrete instantiation. Detection walks generic type arguments.
        Assert.Equal(["Thing"], Recursive("""
            module Test.ConcreteGen

            shape Thing<T> {
              Value: T
              Next: Option<Thing<Integer>>
            }
            """));
    }

    [Fact]
    public void UnionVariantRecursion_IsRecursive()
    {
        // A union recurses through a variant field.
        Assert.Equal(["Tree"], Recursive("""
            module Test.UnionRec

            union Tree {
              Leaf
              Branch(Child: Option<Tree>)
            }
            """));
    }

    [Fact]
    public void TypeCaseRecursion_IsRecursive()
    {
        // A union recurses through a type case it lists (#1241, D8): the
        // case holds a value of its type, as a field does.
        Assert.Equal(["Link", "Node"], Recursive("""
            module Test.TypeCaseRec

            shape Node { Next: Link }

            union Link(Node) {
              End
            }
            """));
        Assert.Equal(["Forest"], Recursive("""
            module Test.TypeCaseSelf

            union Forest(List<Forest>, Integer)
            """));
    }

    [Fact]
    public void MultiNodeCycle_DetectsExactlyTheCycleMembers()
    {
        // A → B → C → A is one SCC {A, B, C}: all three are recursive.
        // W points INTO the cycle (W → A) but the cycle never points back, so W
        // is reachable-to a cycle yet not ON one — it must NOT be flagged. This is
        // the reachability-vs-SCC distinction the single-pass detector must honour.
        // X → Y is an acyclic chain, and Z is a standalone leaf: none recursive.
        var recursive = Recursive("""
            module Test.Graph

            shape A { Link: Option<B> }
            shape B { Link: Option<C> }
            shape C { Link: Option<A> }

            shape W { Into: Option<A> }

            shape X { Down: Option<Y> }
            shape Y { Value: Integer }

            shape Z { Value: Integer }
            """);

        Assert.Equal(["A", "B", "C"], recursive);
    }

    [Fact]
    public void TwoDisjointCycles_BothDetected()
    {
        // Two independent SCCs, each of size 2, plus an acyclic bridge P → A.
        var recursive = Recursive("""
            module Test.TwoCycles

            shape A { Link: Option<B> }
            shape B { Link: Option<A> }

            shape C { Link: Option<D> }
            shape D { Link: Option<C> }

            shape P { Into: Option<A> }
            """);

        Assert.Equal(["A", "B", "C", "D"], recursive);
    }
}
