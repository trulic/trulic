using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A pattern is checked against the type of the position it matches
/// (#1241; #680, #842, #880). A literal of another scalar, a destructuring
/// head of another shape, a list literal and a function call in a pattern
/// position each passed check and failed in the host (CS0029, CS8121, CS0426,
/// CS0246); each is now one error at the pattern. The patterns that fit run.
/// </summary>
public class PatternFitE2ETests
{
    private static List<Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    private const string Union = """
        type Count: Integer
        union U {
          V(N: Option<Integer>)
          X(C: Count)
          Y(L: List<Integer>)
          W
        }
        """;

    [Fact]
    public void PatternsThatFitTheirPosition_Run()
    {
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Test.Fit
            {{Union}}
            shape S {
              M: Integer
            }
            pure Pick(u: U): Integer
              verify "nested" { (U.V(Some(1))) == 1 }
              verify "alias" { (U.X(3)) == 2 }
              verify "other" { (U.W) == 0 }
            {
              return match u {
                V { N: Some(1) } => 1
                X { C: 3 } => 2
                _ => 0
              };
            }
            pure Head(s: S): Integer
              verify "head" { (S { M: 1 }) == 1 }
              verify "wildcard" { (S { M: 2 }) == 0 }
            {
              return match s {
                S { M: 1 } => 1
                _ => 0
              };
            }
            """], withActual: true);
        Assert.Equal(["nested: Pass", "alias: Pass", "other: Pass", "head: Pass", "wildcard: Pass"], rows);
    }

    /// <summary>The literal in a nested <c>Some</c> and the list literal had
    /// no other rule; a literal at an alias field has TransitionAnalyzer's,
    /// and the typing pass's cause is then that one.</summary>
    [Theory]
    [InlineData("V { N: Some(true) } => 1", DiagnosticCodes.LiteralPatternTypeMismatch, 17)]
    [InlineData("X { C: true } => 1", DiagnosticCodes.LiteralPatternTypeMismatch, 12)]
    [InlineData("Y { L: [1] } => 1", DiagnosticCodes.PatternOperandNotConstant, 12)]
    public void APatternThatCannotFitItsPosition_IsOneErrorAtIt(string arm, string code, int column)
    {
        var error = Assert.Single(Errors($$"""
            module Test.Fit
            {{Union}}
            pure Pick(u: U): Integer
              verify "other" { (U.W) == 0 }
            {
              return match u {
                {{arm}}
                _ => 0
              };
            }
            """));
        Assert.Equal(code, error.Code);
        Assert.Equal((13, column), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void AHeadOfAnotherShape_IsOneErrorAtTheHead()
    {
        var error = Assert.Single(Errors("""
            module Test.Fit
            shape S {
              M: Integer
            }
            shape T {
              M: Boolean
            }
            pure Pick(s: S): Integer
              verify "wildcard" { (S { M: 1 }) == 0 }
            {
              return match s {
                T { M: true } => 1
                _ => 0
              };
            }
            """));
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.Equal("the arm head `T` is not the type of the position it matches, `S`, so it can never match; write `_`, which matches any value at this position and so broadens the arm", error.Message);
        Assert.Equal((12, 5), (error.Location.Line, error.Location.Column));
    }

    [Theory]
    [InlineData("name: String", "\"z\"", "> \"m\" => 1", DiagnosticCodes.LiteralPatternTypeMismatch,
        "a comparison pattern orders numbers, and the subject is `String`")]
    [InlineData("v: Instant", "Instant(\"2026-01-01T00:00:00Z\")", "Instant(\"2026-01-01T00:00:00Z\") => 1",
        DiagnosticCodes.PatternOperandNotConstant, "a pattern compares with a constant")]
    public void APatternTheHostCannotMatch_IsOneErrorAtIt(string parameter, string input, string arm, string code, string message)
    {
        var error = Assert.Single(Errors($$"""
            module Test.Fit
            pure Pick({{parameter}}): Integer
              verify "other" { ({{input}}) == 1 }
            {
              return match {{parameter.Split(':')[0]}} {
                {{arm}}
                _ => 0
              };
            }
            """));
        Assert.Equal(code, error.Code);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACallInATableRow_IsOneErrorAtTheCall()
    {
        var error = Assert.Single(Errors("""
            module Test.Fit
            pure Sink(k: Integer): Integer
              verify "identity" { (1) == 1 }
            {
              return k;
            }
            pure Grade(n: Integer): Integer
              verify "three" { (3) == 1 }
              verify "other" { (7) == 0 }
            {
              return table (n) {
                (Sink(3)) => 1
                (_) => 0
              };
            }
            """));
        Assert.Equal(DiagnosticCodes.PatternOperandNotConstant, error.Code);
        Assert.Equal("a pattern compares with a constant, and `Sink(3)` is not one", error.Message);
    }

    /// <summary>
    /// An arm after an unguarded wildcard never runs and the emitter drops it,
    /// so the constant-pattern rule does not check it (§3.15.12): a call, a list
    /// and a comparison with a parameter there, which a live arm refuses with
    /// TRULIC2158, run.
    /// </summary>
    [Theory]
    [InlineData("Sink(3) => 1")]
    [InlineData("[3] => 1")]
    [InlineData("> limit => 1")]
    [InlineData("> (match n { _ => n }) => 1")]
    [InlineData("> (table (n) { (_) => n }) => 1")]
    public void ANonConstantPatternInADeadArm_IsNotChecked(string arm)
    {
        var subject = arm.StartsWith('[') ? "[n]" : "n";
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Test.Fit
            pure Sink(k: Integer): Integer
              verify "identity" { (1) == 1 }
            {
              return k;
            }
            pure Grade(n: Integer, limit: Integer): Integer
              verify "any" { (3, 1) == 0 }
            {
              return match {{subject}} {
                _ => 0
                {{arm}}
              };
            }
            """], withActual: true);
        Assert.Equal(["identity: Pass", "any: Pass"], rows);
    }

    /// <summary>
    /// The same operands in a live arm are one TRULIC2158, at the operand: the
    /// nested <c>match</c> or <c>table</c> they hold types its own dead arms and
    /// leaves the enclosing arm's state as it found it.
    /// </summary>
    [Theory]
    [InlineData("> (match n { _ => n }) => 1")]
    [InlineData("> (table (n) { (_) => n }) => 1")]
    public void ANonConstantOperandInALiveArm_IsOneErrorAtIt(string arm)
    {
        var error = Assert.Single(Errors($$"""
            module Test.Fit
            pure Grade(n: Integer): Integer
              verify "any" { (3) == 0 }
            {
              return match n {
                {{arm}}
                _ => 0
              };
            }
            """));
        Assert.Equal(DiagnosticCodes.PatternOperandNotConstant, error.Code);
        Assert.Equal((6, 8), (error.Location.Line, error.Location.Column));
    }
}
