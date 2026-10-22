using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A variant of a generic union infers its type arguments (#1241, D2): from
/// the slot it fills (a return, a verify row's expected side, a row input at
/// a parameter, an equality operand), from its payload, or from the
/// arguments written on the union (<c>Box&lt;Integer&gt;.Empty</c>). The
/// emitted host spells the instance (<c>Box&lt;long&gt;.Full(1)</c>), so a
/// cell that passes check compiles and its rows run. A variant whose type
/// argument nothing pins is one hole at the variant that names the
/// parameter and the spelling to write.
/// </summary>
public class GenericUnionVariantInferenceE2ETests
{
    private const string Box = """
        union Box<T> {
          Empty
          Full(V: T)
        }
        """;

    /// <summary>Every verify row the source writes runs and passes.</summary>
    private static void AssertRowsPass(string source)
    {
        var rows = ListSlotElementGridTests.RunRows([source], withActual: true);
        var written = System.Text.RegularExpressions.Regex.Count(
            source, "^\\s*verify \"", System.Text.RegularExpressions.RegexOptions.Multiline);
        Assert.True(written > 0, "the cell writes no verify row");
        Assert.Equal(written, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    [Fact]
    public void AVariantAtTheReturn_TakesTheReturnTypesArguments() =>
        AssertRowsPass($$"""
            module Test.GenericVariant
            {{Box}}
            pure Filled(): Box<Integer>
              verify "filled" { () == Box.Full(1) }
            {
              return Box.Full(1);
            }
            pure Emptied(): Box<Integer>
              verify "emptied" { () == Box.Empty }
            {
              return Box.Empty;
            }
            """);

    [Fact]
    public void AVariantOnTheExpectedSideOfARow_TakesTheResultType() =>
        AssertRowsPass($$"""
            module Test.GenericVariant
            {{Box}}
            pure Wrap(n: Integer): Box<Integer>
              verify "a payload" { (3) == Box.Full(3) }
              verify "an empty one" { (0) == Box.Empty }
            {
              return if (n == 0) { Box.Empty } else { Box.Full(n) };
            }
            """);

    [Fact]
    public void AVariantAsARowInput_TakesTheParameterType() =>
        AssertRowsPass($$"""
            module Test.GenericVariant
            {{Box}}
            pure Read(b: Box<Integer>): Integer
              verify "empty" { (Box.Empty) == 0 }
              verify "full" { (Box.Full(4)) == 5 }
            {
              return match b {
                Box.Empty => 0
                Box.Full(v) => v + 1
              };
            }
            """);

    [Fact]
    public void AVariantWithItsArgumentsWritten_IsThatInstance() =>
        AssertRowsPass($$"""
            module Test.GenericVariant
            {{Box}}
            pure Spelled(): Box<Integer>
              verify "spelled" { () == Box<Integer>.Full(2) }
              verify "spelled empty" { () != Box<Integer>.Empty }
            {
              return Box<Integer>.Full(2);
            }
            """);

    [Fact]
    public void AVariantWithNoSlot_TakesItsPayloadsType() =>
        AssertRowsPass($$"""
            module Test.GenericVariant
            {{Box}}
            pure Same(n: Integer): Boolean
              verify "same" { (1) == true }
              verify "other" { (2) == false }
            {
              let b = Box.Full(n);
              return b == Box.Full(1) && b != Box.Empty;
            }
            """);

    [Fact]
    public void AVariantNothingPins_IsOneHoleThatNamesTheSpelling()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.GenericVariant
            {{Box}}
            pure Unpinned(): Integer
              verify "zero" { () == 0 }
            {
              let e = Box.Empty;
              return 0;
            }
            """)]).Diagnostics;
        var hole = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.TypeNotInferred, hole.Code);
        Assert.Equal(
            "cannot infer `T` of `Box` for `Box.Empty`: nothing here pins it. Write `Box<…>.Empty`, "
            + "or use the value where a slot states its type",
            hole.Message);
        Assert.Equal((9, 11), (hole.Location.Line, hole.Location.Column));
    }

    [Fact]
    public void WrittenArgumentsTheUnionDoesNotTake_NameNothing()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Test.GenericVariant
            {{Box}}
            pure Two(): Box<Integer>
              verify "two" { () == Box.Empty }
            {
              return Box<Integer, String>.Empty;
            }
            """)]).Diagnostics;
        var refusal = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.TypeNotInferred, refusal.Code);
        Assert.Equal("`Box<Integer, String>.Empty` names nothing here", refusal.Message);
    }
}
