using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A <c>let</c> takes the type of its value, and a value that has no type of
/// its own (<c>[]</c>, <c>None</c>, a variant of a generic union) takes the
/// one type its uses in the body give it (#1241, D1). A use gives a type as
/// a slot it fills, as an item it adds, or as the other operand of an
/// equality. Two uses that give two types are one error at the value that
/// names both sites. A <c>let</c> over a whole-number constant is an
/// <c>Integer</c>.
/// </summary>
public class WholeBodyLetInferenceE2ETests
{
    private static void AssertRowsPass(string source)
    {
        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        var written = System.Text.RegularExpressions.Regex.Count(
            source, "^\\s*verify \"", System.Text.RegularExpressions.RegexOptions.Multiline);
        Assert.True(written > 0, "the cell writes no verify row");
        Assert.Equal(written, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    private static List<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    [Fact]
    public void AnEmptyList_TakesTheElementAnAddGivesIt() =>
        AssertRowsPass("""
            module Test.Let
            pure Tags(name: String): List<String>
              verify "one tag" { ("a") == ["a"] }
            {
              let tags = [];
              return tags.add(name);
            }
            """);

    [Fact]
    public void AHole_TakesTheSlotALaterUseFills() =>
        AssertRowsPass("""
            module Test.Let
            union Box<T> {
              Empty
              Full(V: T)
            }
            pure Nothing(n: Integer): Option<Integer>
              verify "none" { (1) == None }
            {
              let o = None;
              return o;
            }
            pure Chained(): List<Integer>
              verify "empty" { () == [] }
            {
              let tags = [];
              let other = tags;
              return other;
            }
            pure Emptied(): Box<Integer>
              verify "empty box" { () == Box.Empty }
            {
              let e = Box.Empty;
              return e;
            }
            """);

    [Fact]
    public void ALetOverAWholeNumberConstant_IsAnInteger()
    {
        const string Source = """
            module Test.Let
            pure Big(): Integer
              verify "past 32 bits" { () == 2147483648 }
            {
              let m = 2147483647;
              let big = m + 1;
              return big;
            }
            """;
        AssertRowsPass(Source);
        var module = TrulicParser.Parse(Source);
        var typed = ModuleAnalysis.Build(module, [module]).Typed;
        var lets = module.Declarations.OfType<FunctionDecl>().Single().Body!.Statements.OfType<LetStatement>().ToList();
        Assert.All(lets, let => Assert.Equal("Integer", typed.TypeOf(let)?.Type.Name));
    }

    [Fact]
    public void UsesThatGiveTwoTypes_AreOneErrorThatNamesBothSites()
    {
        var errors = Errors("""
            module Test.Let
            pure Two(name: String, n: Integer): Integer
              verify "zero" { ("a", 1) == 0 }
            {
              let tags = [];
              let a = tags.add(name);
              let b = tags.add(n);
              return 0;
            }
            """);
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Equal(
            "`[]` is used as `List<String>` at 6:11 and as `List<Integer>` at 7:11, which are not one type. "
            + "State it: `let tags: … = …`",
            error.Message);
        Assert.Equal((5, 14), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void AHoleNoUsePins_IsStillRefused()
    {
        var error = Assert.Single(Errors("""
            module Test.Let
            pure Unused(): Integer
              verify "zero" { () == 0 }
            {
              let tags = [];
              return tags.length();
            }
            """));
        Assert.Equal(DiagnosticCodes.ListLiteralNeedsElementType, error.Code);
    }

    /// <summary>A chain of lets, each pinned only by the next, is reached
    /// whatever its length: the rounds run until no use pins a new one
    /// (Codex P2, review N3).</summary>
    [Fact]
    public void ALongChainOfLets_TakesTheTypeItsLastUseGives() =>
        AssertRowsPass("""
            module Test.Let
            pure Chain(name: String): List<String>
              verify "one tag" { ("a") == ["a"] }
            {
              let a = [];
              let b = a;
              let c = b;
              let d = c;
              let e = d;
              let f = e;
              let g = f;
              return g.add(name);
            }
            """);

    /// <summary>At the end of a long chain, two uses that give two types
    /// are still the one error that names both sites.</summary>
    [Fact]
    public void ALongChainWhoseUsesDisagree_IsOneErrorThatNamesBothSites()
    {
        var error = Assert.Single(Errors("""
            module Test.Let
            pure Chain(name: String, n: Integer): Integer
              verify "zero" { ("a", 1) == 0 }
            {
              let a = [];
              let b = a;
              let c = b;
              let d = c;
              let e = d;
              let f = e;
              let x = f.add(name);
              let y = f.add(n);
              return 0;
            }
            """));
        Assert.Equal(DiagnosticCodes.TypeNotInferred, error.Code);
        Assert.Contains("is used as `List<String>` at 11:11 and as `List<Integer>` at 12:11", error.Message);
    }
}
