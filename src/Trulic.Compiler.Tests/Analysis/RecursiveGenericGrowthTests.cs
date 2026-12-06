using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A generic recursion that grows a type argument is TRULIC2193 at each
/// member that grows it (#1576); a recursion that repeats a finite set of
/// arguments is not.
/// </summary>
public class RecursiveGenericGrowthTests
{
    private const string Growth = DiagnosticCodes.RecursiveGenericGrowth;

    [Theory]
    [InlineData("\n  check Count >= 0 rejects E.Invalid")]
    [InlineData("")]
    public void TheIssueShape_IsRefusedAtEachGrowingField(string check)
    {
        var diagnostics = Diagnostics($$"""
            module Test.Recursive

            error E { Invalid }

            shape Wrap<T> { Item: T }

            shape Node<T> {
              Count: Integer
              Left: Option<Node<Wrap<T>>>
              Right: Option<Node<Wrap<T>>>{{check}}
            }
            """);

        Assert.Equal(
            [
                ("Test.Recursive", Growth, 9, 9, Message("Left")),
                ("Test.Recursive", Growth, 10, 10, Message("Right")),
            ],
            diagnostics);

        static string Message(string field) =>
            $"Field '{field}' of 'Node' passes 'Wrap<T>' for 'T' in 'Node<Wrap<T>>', and the recursion comes back to it, " +
            "so the type argument grows at every level and the boundary writer cannot be generated. " +
            "Pass a type parameter unchanged or a fixed type.";
    }

    public static TheoryData<string, (string Module, int Line, int Column)[]> GrowingForms() => new()
    {
        // The writer writes Box's parameter, so the Node inside its argument is written.
        { """
          module Test.Grow
          shape Wrap<T> { Item: T }
          shape Box<U> { Held: U }
          shape Node<T> {
            Next: Option<Box<Node<Wrap<T>>>>
          }
          """, [("Test.Grow", 5, 9)] },
        { """
          module Test.Grow
          shape Wrap<T> { Item: T }
          shape Ping<T> { Next: Option<Pong<Wrap<T>>> }
          shape Pong<U> { Back: Option<Ping<U>> }
          """, [("Test.Grow", 3, 23)] },
        { """
          module Test.Grow
          shape Wrap<T> { Item: T }
          entity Node<T> {
            Id: String
            Kids: List<Node<Wrap<T>>>
          }
          """, [("Test.Grow", 5, 9)] },
        { """
          module Test.Grow
          shape Wrap<T> { Item: T }
          union Tree<T> {
            Leaf(Value: T)
            Branch(Left: Tree<Wrap<T>>, Right: Option<Tree<Wrap<T>>>)
          }
          """, [("Test.Grow", 5, 16), ("Test.Grow", 5, 38)] },
        { """
          module Test.Grow
          shape Wrap<T> { Item: T }
          shape Cell<T> { Next: Option<Choice<T>> }
          union Choice<T>(Cell<Wrap<T>>, String)
          """, [("Test.Grow", 4, 17)] },
        { """
          module Test.Grow
          shape Wrap<T> { Item: T }
          shape Pair<A, B> { Next: Option<Pair<B, Wrap<A>>> }
          """, [("Test.Grow", 3, 26)] },
    };

    [Theory]
    [MemberData(nameof(GrowingForms))]
    public void AGrowingRecursion_IsRefusedAtTheMemberThatGrowsIt(
        string source, (string Module, int Line, int Column)[] expected)
    {
        Assert.Equal(
            expected.Select(site => (site.Module, Growth, site.Line, site.Column)),
            Diagnostics(source).Select(d => (d.Module, d.Code, d.Line, d.Column)));
    }

    [Fact]
    public void AnImportedDeclarationThatWritesItsParameter_CarriesTheGrowthIn()
    {
        var diagnostics = Diagnostics(
            """
            module Test.Lib
            shape Wrap<T> { Item: T }
            shape Box<U> { Held: U }
            """,
            """
            module Test.App
            import Test.Lib
            shape Node<T> { Next: Option<Box<Node<Wrap<T>>>> }
            """);

        Assert.Equal([("Test.App", Growth, 3, 23)], diagnostics.Select(d => (d.Module, d.Code, d.Line, d.Column)));
    }

    [Theory]
    [InlineData("shape Node<T> { Value: T\n Left: Option<Node<T>>\n Kids: List<Node<T>> }")]
    [InlineData("shape Node<T> { Value: T\n Left: Option<Node<T>>\n Fixed: Option<Node<String>> }")]
    [InlineData("shape Pair<A, B> { First: A\n Second: B\n Next: Option<Pair<B, A>> }")]
    [InlineData("shape Tag<U> { Name: String }\nshape Node<T> { Next: Option<Node<T>>\n Tag: Option<Tag<Node<Wrap<T>>>> }")]
    [InlineData("shape Page<T> { Items: List<Wrap<T>>\n Size: Integer }\nshape Book { Pages: List<Page<Wrap<String>>> }")]
    [InlineData("union Tree<T> { Leaf(Value: T)\n Branch(Left: Tree<T>, Right: Option<Tree<String>>) }")]
    public void ARecursionOverAFiniteSetOfArguments_IsAccepted(string declarations)
    {
        Assert.Empty(Diagnostics($"module Test.Finite\nshape Wrap<T> {{ Item: T }}\n{declarations}"));
    }

    [Fact]
    public void TheCode_IsBand2NonOverridable() =>
        Assert.False(
            Trulic.Compiler.Config.ConfigSeverityPolicy.ConfigSeverityPolicyFunctions.IsOverridable(2, Growth));

    private static List<(string Module, string Code, int Line, int Column, string Message)> Diagnostics(params string[] sources) =>
        SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).ModuleDiagnostics
            .Where(entry => entry.Diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(entry => (Module: entry.ModuleName ?? "", entry.Diagnostic.Code, entry.Diagnostic.Location.Line,
                entry.Diagnostic.Location.Column, entry.Diagnostic.Message))
            .OrderBy(entry => entry.Module, StringComparer.Ordinal)
            .ThenBy(entry => entry.Line)
            .ThenBy(entry => entry.Column)
            .ToList();
}
