using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="VerifyExpectationAnalyzer"/> (ADR-0012, TRULIC2068):
/// a single-field <c>is { … }</c> comparison must use the colon binder; only a
/// whole-subject predicate stays bare.
/// </summary>
public class VerifyExpectationAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source) =>
        VerifyExpectationAnalyzer.Analyze(TrulicParser.Parse(source)).ToList();

    private const string Header = """
        module Test
        shape Order {
          Total: Decimal
          Items: List<Integer>
        }
        """;

    [Fact]
    public void ColonlessFieldComparison_IsRejected_WithTRULIC2068()
    {
        var diags = Analyze(Header + """

            pure Check(o: Order): Order
              verify "bad" {
                (Order { Total: 40.00, Items: [1] }) is { Total > 30.00 }
              }
            {
              return o;
            }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ColonlessFieldComparison, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("Total", d.Message);
        Assert.Contains("Total: > 30.00", d.Message);
    }

    /// <summary>A second comparison on the field the item before it
    /// compares suggests the one chain an <c>is { … }</c> takes (#1353), not
    /// a second item on the field.</summary>
    [Theory]
    [InlineData("Total > 30.00, Total < 100.00")]
    [InlineData("Total: > 30.00, Total < 100.00")]
    public void ASecondComparisonOnOneField_SuggestsTheJoinedChain(string items)
    {
        var diags = Analyze(Header + $$"""

            pure Check(o: Order): Order
              verify "range" {
                (Order { Total: 40.00, Items: [1] }) is { {{items}} }
              }
            {
              return o;
            }
            """);

        var joined = diags.Last();
        Assert.Equal(DiagnosticCodes.ColonlessFieldComparison, joined.Code);
        Assert.Contains("join it to the item before it", joined.Message, StringComparison.Ordinal);
        Assert.Contains("'Total: > 30.00 && < 100.00'", joined.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ColonBoundComparison_IsAccepted()
    {
        var diags = Analyze(Header + """

            pure Check(o: Order): Order
              verify "ok" {
                (Order { Total: 40.00, Items: [1] }) is { Total: > 30.00 }
              }
            {
              return o;
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void WholeSubjectPredicate_StaysBare_AndIsAccepted()
    {
        var diags = Analyze(Header + """

            pure Check(o: Order): Order
              verify "ok" {
                (Order { Total: 40.00, Items: [1] }) is { Items.contains(1) }
              }
            {
              return o;
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ColonlessDottedFieldComparison_IsRejected()
    {
        // A dotted field path (`Result.Total`) colon-less comparison is a field
        // comparison too — the QualifiedIdentifierExpr branch of IsFieldPath.
        var diags = Analyze(Header + """

            pure Check(o: Order): Order
              verify "bad" {
                (Order { Total: 40.00, Items: [1] }) is { Items.Length > 0 }
              }
            {
              return o;
            }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.ColonlessFieldComparison, d.Code);
    }

    [Fact]
    public void MethodCallPredicate_IsNotFlagged()
    {
        // A comparison whose LHS is not a bare field path (a method call) is a
        // whole-subject predicate, left bare.
        var diags = Analyze(Header + """

            pure Check(o: Order): Order
              verify "ok" {
                (Order { Total: 40.00, Items: [1] }) is { Items.Length + 1 > 1 }
              }
            {
              return o;
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ColonValueEquality_IsAccepted()
    {
        var diags = Analyze(Header + """

            pure Check(o: Order): Order
              verify "ok" {
                (Order { Total: 40.00, Items: [1] }) is { Total: 40.00 }
              }
            {
              return o;
            }
            """);
        Assert.Empty(diags);
    }

    /// <summary>A comparison on a path of three or more segments that ends in
    /// a built-in member reads the member of the value the path names. The
    /// parser builds the path at the comparison, so the path and its prefix
    /// share a place, and the typed table keeps them apart (#1249).</summary>
    [Fact]
    public void ADeepPathComparison_ReadsTheMemberOfItsPrefix()
    {
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test

            shape Inner {
              Items: List<Integer>
              S: String
            }

            shape Order {
              In: Inner
            }

            pure Make(n: Integer): Order
              verify "ex" {
                (2) is { In.S.Length: > 0 }
                (2) is { In.Items.Length: >= 2 }
                (2) is { In.Items: { Length: > 1 } }
              }
            {
              return Order { In: Inner { Items: List.Repeat(1, n), S: "a" } };
            }
            """)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);

        Assert.Empty(errors);
    }
}
