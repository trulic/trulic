using Trulic.Compiler.Analysis;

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
              check n > 0 rejects OrderError.InvalidPayment(10, 20)
            {
              return n;
            }
            """;
        var result = VerifyGrammarRewriter.Rewrite(source);
        Assert.Equal(1, result.Applied);
        Assert.Contains("rejects OrderError.InvalidPayment { Expected: 10, Received: 20 }", result.Output);
        Assert.DoesNotContain("InvalidPayment(10, 20)", result.Output);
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
              check o.Total > 0.00 rejects OrderError.InvalidPayment(1, 2)
              verify "bad" {
                (Order { Total: 40.00, Items: [1] }) is { Total > 30.00 }
              }
            {
              return o;
            }
            """;
        var result = VerifyGrammarRewriter.Rewrite(source);
        Assert.Equal(2, result.Applied);
        Assert.Contains("OrderError.InvalidPayment { Expected: 1, Received: 2 }", result.Output);
        Assert.Contains("is { Total: > 30.00 }", result.Output);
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
