using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="VerifyGrammarRewriter"/> — the <c>compile fix</c>
/// migrations for ADR-0012 (colon binder) and ADR-0013 (named-record
/// construction). Output is pinned exactly: a migration must preserve every
/// other character of the source.
/// </summary>
public class VerifyGrammarRewriterTests
{
    [Fact]
    public void PositionalConstruction_IsRewritten_ToNamedRecord_InDeclaredOrder()
    {
        var source = """
            module Test
            error OrderError {
              InvalidPayment(Expected: Integer, Received: Integer)
            }
            pure Pay(n: Integer): Integer
              rejects OrderError
              check n > 0 rejects InvalidPayment(10, 20)
            {
              return n;
            }
            """;
        var result = VerifyGrammarRewriter.Rewrite(source);
        Assert.Equal(1, result.Applied);
        Assert.Contains("rejects InvalidPayment { Expected: 10, Received: 20 }", result.Output);
        Assert.DoesNotContain("InvalidPayment(10, 20)", result.Output);
    }

    /// <summary>A bare positional pattern is rewritten under the same D45
    /// conditions as a bare call: the arm destructures the case by name, with
    /// or without a system to read.</summary>
    [Fact]
    public void ABarePositionalPattern_IsRewritten_ToTheRecordPattern()
    {
        var source = """
            module Test
            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }
            pure Area(s: Shape): Integer {
              return match s {
                Rect(w, h) => w * h,
                Dot => 0,
              };
            }
            """;
        var expected = source.Replace("Rect(w, h) =>", "Rect { Width: w, Height: h } =>", StringComparison.Ordinal);
        Assert.NotEqual(source, expected);

        var alone = VerifyGrammarRewriter.Rewrite(source);
        Assert.Equal(1, alone.Applied);
        Assert.Equal(expected, alone.Output);
        var withSystem = VerifyGrammarRewriter.Rewrite(source, [TrulicParser.Parse(source)]);
        Assert.Equal(1, withSystem.Applied);
        Assert.Equal(expected, withSystem.Output);
    }

    /// <summary>The fixer rewrites only a bare call or pattern (D45): a positional case
    /// written under its owner keeps its TRULIC2067 and is left to its
    /// author.</summary>
    [Fact]
    public void AQualifiedPositionalConstruction_IsLeftToItsAuthor()
    {
        var source = """
            module Test
            error OrderError {
              InvalidPayment(Expected: Integer, Received: Integer)
            }
            pure Pay(n: Integer): Integer
              rejects OrderError
              check n > 0 rejects OrderError.InvalidPayment(10, 20)
            {
              return n;
            }
            """;
        Assert.Equal(source, VerifyGrammarRewriter.Rewrite(source).Output);
        Assert.Equal(source, VerifyGrammarRewriter.Rewrite(source, [TrulicParser.Parse(source)]).Output);
    }

    /// <summary>The fixer leaves a bare call of a generic union's case (D45,
    /// R-R17): unslotted, the call and the brace infer the parameter
    /// differently, so the brace may not build. With or without a system to
    /// read.</summary>
    [Fact]
    public void ABarePositionalCaseOfAGenericUnion_IsLeftToItsAuthor()
    {
        var source = """
            module Test
            union Box<T> {
              Pair(X: Integer, Y: Integer)
              Full(V: T)
            }
            pure F(): Integer {
              let p = Pair(1, 2);
              return 1;
            }
            """;
        Assert.Equal(source, VerifyGrammarRewriter.Rewrite(source).Output);
        Assert.Equal(source, VerifyGrammarRewriter.Rewrite(source, [TrulicParser.Parse(source)]).Output);
    }

    [Fact]
    public void ColonlessComparison_IsRewritten_WithInsertedColon()
    {
        var source = """
            module Test
            shape Order {
              Total: Decimal
              Items: List<Integer>
            }
            pure Check(o: Order): Order
              verify "bad" {
                (Order { Total: 40.00, Items: [1] }) is { Total > 30.00 }
              }
            {
              return o;
            }
            """;
        var result = VerifyGrammarRewriter.Rewrite(source);
        Assert.Equal(1, result.Applied);
        Assert.Contains("is { Total: > 30.00 }", result.Output);
    }

    /// <summary>An <c>is { … }</c> states one condition per field (#1353):
    /// colon-less comparisons on one field, written next to each other or
    /// after a chain on it, become one chain, and the fixed module analyses
    /// clean of both the colon rule and the repeat rule. A comment the join
    /// would drop stays, and so does a condition <c>&amp;&amp;</c> cannot extend (an `||`
    /// chain, a whole-expression entry): there each item only gets its colon.</summary>
    [Theory]
    [InlineData("Total > 30.00, Total < 100.00", "Total: > 30.00 && < 100.00")]
    [InlineData("Total > 30.00,\n      Total < 100.00, Total != 50.00", "Total: > 30.00 && < 100.00 && != 50.00")]
    [InlineData("Total: > 30.00, Total < 100.00", "Total: > 30.00 && < 100.00")]
    [InlineData("Total > 30.00, Items.Length: 1, Total < 100.00", "Total: > 30.00, Items.Length: 1, Total: < 100.00")]
    [InlineData("Total > 30.00, // lower bound\n      Total < 100.00", "Total: > 30.00, // lower bound\n      Total: < 100.00")]
    [InlineData("Total: > 30.00 && true, Total < 100.00", "Total: > 30.00 && true, Total: < 100.00")]
    [InlineData("Total: > 90.00 || < 50.00, Total != 40.00", "Total: > 90.00 || < 50.00, Total: != 40.00")]
    [InlineData("Items.Length: > 0, Items /* count */ .Length < 3", "Items.Length: > 0, Items /* count */ .Length: < 3")]
    public void ColonlessComparisonsOnOneField_AreJoinedIntoOneChain(string items, string expected)
    {
        var source = $$"""
            module Test
            shape Order {
              Total: Decimal
              Items: List<Integer>
            }
            pure Check(o: Order): Order
              verify "range" {
                (Order { Total: 40.00, Items: [1] }) is { {{items}} }
              }
            {
              return o;
            }
            """;
        var result = VerifyGrammarRewriter.Rewrite(source);

        Assert.Contains($"is {{ {expected} }}", result.Output);
        var codes = SemanticAnalyzer.Analyze([TrulicParser.Parse(result.Output!)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Code).ToList();
        Assert.DoesNotContain(DiagnosticCodes.ColonlessFieldComparison, codes);
        if (!expected.Contains(',', StringComparison.Ordinal))
            Assert.DoesNotContain(DiagnosticCodes.DuplicateFieldName, codes);
    }

    [Fact]
    public void MalformedArity_MismatchedArgCount_IsLeftForTheAuthor()
    {
        // Two-field variant constructed with one arg: the field mapping is
        // ambiguous, so the rewriter declines (the diagnostic still fires).
        var source = """
            module Test
            error OrderError {
              InvalidPayment(Expected: Integer, Received: Integer)
            }
            pure Pay(n: Integer): Integer
              rejects OrderError
              check n > 0 rejects OrderError.InvalidPayment(10)
            {
              return n;
            }
            """;
        var result = VerifyGrammarRewriter.Rewrite(source);
        Assert.Equal(0, result.Applied);
        Assert.Equal(source, result.Output);
    }

    [Fact]
    public void ParseError_ReturnsNullOutput()
    {
        var result = VerifyGrammarRewriter.Rewrite("module Test\npure Broken(:");
        Assert.Null(result.Output);
        Assert.Equal(0, result.Applied);
        Assert.NotEmpty(result.Diagnostics);
    }

    [Fact]
    public void BothMigrations_InOneFile_AreAppliedTogether()
    {
        var source = """
            module Test
            error OrderError {
              InvalidPayment(Expected: Integer, Received: Integer)
            }
            shape Order {
              Total: Decimal
              Items: List<Integer>
            }
            pure Check(o: Order): Order
              rejects OrderError
              check o.Total > 0.00 rejects InvalidPayment(1, 2)
              verify "bad" {
                (Order { Total: 40.00, Items: [1] }) is { Total > 30.00 }
              }
            {
              return o;
            }
            """;
        var result = VerifyGrammarRewriter.Rewrite(source);
        Assert.Equal(2, result.Applied);
        Assert.Contains("rejects InvalidPayment { Expected: 1, Received: 2 }", result.Output);
        Assert.Contains("is { Total: > 30.00 }", result.Output);
    }

    [Fact]
    public void NestedPositionalConstruction_IsFullyMigrated_AndReparses()
    {
        // A positional construction nested in another's args: a single back-to-
        // front pass would slice the outer replacement from the original source
        // and lose the inner migration. The fixpoint loop migrates both.
        var source = """
            module Test
            union Nest {
              Outer(A: Integer, B: Integer)
              Inner(X: Integer, Y: Integer)
            }
            pure Make(): Nest {
              return Outer(Inner(1, 2), 3);
            }
            """;
        var result = VerifyGrammarRewriter.Rewrite(source);

        Assert.Equal(2, result.Applied);
        Assert.Contains("Outer { A: Inner { X: 1, Y: 2 }, B: 3 }", result.Output);
        Assert.DoesNotContain("Inner(1, 2)", result.Output);
        Assert.DoesNotContain("Outer(Inner", result.Output);

        // The migrated output must be syntactically valid Trulic.
        var (module, diagnostics) = TrulicParser.TryParse(result.Output!);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void NothingToMigrate_ReturnsSourceUnchanged()
    {
        var source = """
            module Test
            pure Id(n: Integer): Integer {
              return n;
            }
            """;
        var result = VerifyGrammarRewriter.Rewrite(source);
        Assert.Equal(0, result.Applied);
        Assert.Equal(source, result.Output);
    }
}
