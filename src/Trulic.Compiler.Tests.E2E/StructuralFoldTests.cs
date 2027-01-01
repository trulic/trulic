using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class StructuralFoldTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThePublicEntryAndTheFoldCanWalkADeepTree(bool fixedArgument)
    {
        var treeType = fixedArgument ? "Tree<Integer>" : "Tree";
        var assembly = TimeTextJsonBoundaryGridTests.Compile($$"""
            module Test.Deep
            union {{(fixedArgument ? "Tree<T>" : "Tree")}} {
              Leaf(Size: {{(fixedArgument ? "T" : "Integer")}})
              More(Child: {{treeType}})
            }
            pure Count(tree: {{treeType}}): Integer {
              return fold tree {
                Leaf(n) => n
                More(total) => total + 1
              }
              verify "a leaf" { (Leaf(1)) == 1 }
            }
            """);
        System.Reflection.ConstructorInfo Case(string name)
        {
            var owner = fixedArgument ? "Tree`1" : "Tree";
            var type = assembly.GetType($"Test.Deep.{owner}+Variants+{name}", true)!;
            return (fixedArgument ? type.MakeGenericType(typeof(long)) : type).GetConstructors().Single();
        }
        var leaf = Case("Leaf");
        var more = Case("More");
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

    [Theory]
    [InlineData("verify")]
    [InlineData("with")]
    [InlineData("rounded")]
    public void AClosedShapePatternFoldsAParameterWithAContextualName(string parameter)
    {
        var source = $$"""
            module Test.Sizes
            shape Tree<T> { Size: T, Parts: List<Tree<T>> }
            pure Size({{parameter}}: Tree<Integer>): Integer {
              return fold {{parameter}} {
                Tree<Integer> { Size: n, Parts: counts } => n + counts.sum(m => m)
              }
              verify "two levels" {
                (Tree<Integer> { Size: 1, Parts: [Tree<Integer> { Size: 2, Parts: [] }] }) == 3
              }
            }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(VerifyOutcome.Pass, Assert.Single(VerifyPredicateEmitGridTests.RunVerifyRows(source)).Outcome);
    }

    [Fact]
    public void ARejectingInputCallRunsBeforeTheWalk()
    {
        const string source = """
            module Test.Call
            error Bad { Empty }
            union Tree { Leaf(Size: Integer), Wrap(Child: Tree) }
            private pure Build(n: Integer): Tree rejects Bad
              check n > 0 rejects Bad.Empty
            {
              return Wrap(Leaf(n))
              verify "build" {
                (0) rejects Bad.Empty
                (2) == Wrap(Leaf(2))
              }
            }
            pure Count(n: Integer): Integer rejects Bad {
              return fold Build(n) { Leaf(k) => k, Wrap(k) => k + 1 }
              verify "propagate" {
                (0) rejects Bad.Empty
                (2) == 3
              }
            }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(Enumerable.Repeat(VerifyOutcome.Pass, 4),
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
