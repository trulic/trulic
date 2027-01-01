using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public sealed class StructuralFoldTests
{
    [Theory]
    [InlineData("n")]
    [InlineData("Amount(n)")]
    public void AChildCannotRejectThroughTheDeclaredResultType(string result)
    {
        Assert.Equal(["TRULIC2237"], Errors($$"""
            module Test.Trees
            union Tree { Leaf(Size: Integer), Wrap(Child: Tree) }
            type Amount: Integer
              check value > 0 rejects Negative
              verify "valid" {
                (1) == 1
                (0) rejects Negative
              }
            pure Count(node: Tree): Amount rejects Amount.Negative {
              return fold node { Leaf(n) => {{result}}, Wrap(_) => 1 }
              verify "nodes" {
                (Leaf(1)) == 1
                (Wrap(Leaf(0))) rejects Amount.Negative
              }
            }
            """));
    }

    [Fact]
    public void ASecondaryTypeErrorCannotHideAnUnsupportedChildRoute()
    {
        var errors = Errors("""
            module Test.Trees
            shape Tree { Parts: List<List<Tree>> }
            pure Count(tree: Tree): Integer {
              return fold tree { Tree { Parts: ns } => 1 + ns.sum(n => n) }
            }
            """);
        Assert.Equal(["TRULIC2120", "TRULIC2237"], errors);
    }

    [Fact]
    public void AnOrdinaryReturnOfFoldEndsAtTheNextMatchArm()
    {
        Assert.Empty(Errors("""
            module Test.Trees
            union Tree { Leaf(Size: Integer), Wrap(Child: Tree) }
            pure Size(node: Tree, fold: Integer): Integer {
              match node {
                Leaf(_) => return fold
                Wrap(_) => return 3
              }
            }
            """));
    }

    [Theory]
    [InlineData("shape Tree { Parts: List<List<Tree>> }")]
    [InlineData("shape Tree { Parts: Option<List<Tree>> }")]
    [InlineData("shape Tree { Parts: List<Part> }\nshape Part { Inner: Tree }")]
    [InlineData("shape Tree { Parts: List<Integer> }")]
    public void AChildMustHaveTheSameTypeInOneSupportedPosition(string declaration)
    {
        var errors = Errors($$"""
            module Test.Trees
            {{declaration}}
            pure Count(tree: Tree): Integer {
              return fold tree { Tree { Parts: _ } => 1 }
            }
            """);
        Assert.Equal(["TRULIC2237"], errors);
    }

    [Theory]
    [InlineData("Leaf => 1", "TRULIC2077", "TRULIC2237")]
    [InlineData("Leaf => 1, More(n) => n, More(m) => m", "TRULIC2237")]
    [InlineData("Leaf => 1, _ => 2", "TRULIC2237", "TRULIC2237")]
    [InlineData("Leaf => 1, More(Leaf) => 2", "TRULIC2077", "TRULIC2237")]
    [InlineData("Leaf => 1, More(n) when n > 0 => n", "TRULIC2097", "TRULIC2077", "TRULIC2237")]
    [InlineData("Leaf => 1, More(n) => n.Child", "TRULIC2123")]
    [InlineData("Leaf => 1, More(_) => Count(tree)", "TRULIC2038")]
    [InlineData("Leaf => 1, More(_) => { return 2 }", "TRULIC2050", "TRULIC2237")]
    public void EachCaseContributesOneValue(string arms, params string[] expected)
    {
        Assert.Equal(expected, Errors($$"""
            module Test.Trees
            union Tree { Leaf, More(Child: Tree) }
            pure Count(tree: Tree): Integer {
              return fold tree { {{arms}} }
            }
            """));
    }

    [Theory]
    [InlineData("contextual", " using [Moment]", "2", "TRULIC2237")]
    [InlineData("pure", " rejects Bad", "reject Bad.No", "TRULIC2237")]
    [InlineData("pure", " rejects Bad", "match tree { Leaf => reject Bad.No, More(_) => 2 }", "TRULIC2050")]
    public void OnlyAPureFunctionCanFoldAndAnArmCannotReject(string kind, string suffix, string body, string expected)
    {
        Assert.Equal([expected], Errors($$"""
            module Test.Trees
            error Bad { No }
            union Tree { Leaf, More(Child: Tree) }
            {{kind}} Count(tree: Tree): Integer{{suffix}} {
              return fold tree { Leaf => 1, More(_) => {{body}} }
            }
            """));
    }

    private static string[] Errors(string source)
    {
        var module = TrulicParser.Parse(source);
        Assert.Empty(module.SyntaxTree.Diagnostics);
        return [.. SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code.StartsWith("TRULIC2", StringComparison.Ordinal))
            .Select(d => d.Code)];
    }
}
