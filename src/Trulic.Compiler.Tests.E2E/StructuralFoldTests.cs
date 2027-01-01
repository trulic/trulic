using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class StructuralFoldTests
{
    [Fact]
    public void ThePublicEntryAndTheFoldCanWalkADeepTree()
    {
        var assembly = TimeTextJsonBoundaryGridTests.Compile("""
            module Test.Deep
            union Tree {
              Leaf(Size: Integer)
              More(Child: Tree)
            }
            pure Count(tree: Tree): Integer {
              return fold tree {
                Leaf(n) => n
                More(total) => total + 1
              }
              verify "a leaf" { (Leaf(1)) == 1 }
            }
            """);
        var leaf = assembly.GetType("Test.Deep.Tree+Variants+Leaf", true)!.GetConstructors().Single();
        var more = assembly.GetType("Test.Deep.Tree+Variants+More", true)!.GetConstructors().Single();
        var count = assembly.GetType("Test.Deep.DeepFunctions", true)!.GetMethod("Count")!;
        var tree = leaf.Invoke([1L]);
        for (var i = 0; i < 30_000; i++) tree = more.Invoke([tree]);
        Assert.Equal(30_001L, count.Invoke(null, [tree]));
        var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => count.Invoke(null, [more.Invoke([null])]));
        Assert.IsType<ArgumentNullException>(error.InnerException);
    }

    [Fact]
    public void FoldIsStillALocalNameAndTheInputCanBeCheckedBeforeTheWalk()
    {
        const string source = """
            module Test.Bound
            error Bad { Empty }
            union Tree { Leaf(Size: Integer), Wrap(Subtree: Tree) }
            pure Keep(fold: Integer): Integer {
              return fold
              verify "keep" { (2) == 2 }
            }
            pure Size(fold: Tree, allow: Boolean): Integer rejects Bad
              check allow rejects Bad.Empty
            {
              return fold fold {
                Leaf(n) => Keep(n)
                Wrap(size) => size
              }
              verify "check before the walk" {
                (Wrap(Leaf(4)), true) == 4
                (Leaf(0), false) rejects Bad.Empty
              }
            }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal([VerifyOutcome.Pass, VerifyOutcome.Pass, VerifyOutcome.Pass],
            VerifyPredicateEmitGridTests.RunVerifyRows(source).Select(row => row.Outcome));
    }

    [Fact]
    public void ChildResultsRespectFieldOrderListOrderAndAbsence()
    {
        const string source = """
            module Test.Trees
            union Offer {
              Discount(AmountOff: Integer)
              Less(Left: Offer, Right: Offer)
              Group(Members: List<Offer>)
            }
            pure Amount(offer: Offer): Integer {
              return fold offer {
                Discount(n) => n
                Less { Right: b, Left: a } => a - b
                Group(values) => values.fold(0, (n, v) => n * 10 + v)
              }
              verify "each position" {
                (Group([Less { Left: Discount(8), Right: Discount(5) }, Discount(4)])) == 34
                (Group([])) == 0
              }
            }
            shape Approval { Amount: Integer, Next: Option<Approval> }
            pure Total(item: Approval, extra: Integer): Integer {
              return fold item {
                Approval { Amount: n, Next: rest } => n + extra + match rest { Some(v) => v, None => 0 }
              }
              verify "stop at none" {
                (Approval { Amount: 2, Next: Some(Approval { Amount: 5, Next: None }) }, 1) == 9
              }
            }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal([VerifyOutcome.Pass, VerifyOutcome.Pass, VerifyOutcome.Pass],
            VerifyPredicateEmitGridTests.RunVerifyRows(source).Select(row => row.Outcome));
    }
}
