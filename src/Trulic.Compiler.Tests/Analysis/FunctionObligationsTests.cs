using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The obligation map (#204): <see cref="ContractValidator.ObligationsOf"/>
/// counts each function's rows the way the obligation diagnostics judge them,
/// and <see cref="FunctionObligations.Summary"/> is the line the docs and the
/// CodeLens show.
/// </summary>
public class FunctionObligationsTests
{
    private const string Source = """
        module Test.Obligations

        error SizeError {
          TooSmall
          TooLarge
          Odd
        }

        pure Clamp(n: Integer): Integer
          rejects SizeError
          verify "rows" {
            (5) == 5
            (0) rejects SizeError.TooSmall
            (99) rejects SizeError.TooLarge
          }
        {
          if (n < 1) {
            reject SizeError.TooSmall;
          }
          if (n > 9) {
            reject SizeError.TooLarge;
          }
          return n;
        }

        pure Even(n: Integer): Integer
          rejects SizeError
          verify "rows" {
            (2) == 2
            (0) rejects SizeError.TooSmall
          }
        {
          if (n < 1) {
            reject SizeError.TooSmall;
          }
          if (n > 9) {
            reject SizeError.TooLarge;
          }
          if (n == 3) {
            reject SizeError.Odd;
          }
          return n;
        }

        pure Sign(n: Integer): Integer
          verify "one side" {
            (5) == 1
          }
        {
          if (n > 100) {
            return 2;
          }
          if (n < -100) {
            return -2;
          }
          if (n > 0) {
            return 1;
          }
          if (n < 0) {
            return -1;
          }
          return 0;
        }

        pure Unverified(n: Integer): Integer
        {
          return n;
        }
        """;

    [Fact]
    public void EachFunctionWithABody_IsCountedInDeclarationOrder()
    {
        var module = TrulicParser.Parse(Source);

        var obligations = ContractValidator.ObligationsOf(module, [module]);

        Assert.Equal(
            [
                new FunctionObligations("Clamp", 1, 1, ["TooLarge", "TooSmall"], []),
                new FunctionObligations("Even", 1, 1, ["Odd", "TooLarge", "TooSmall"], ["Odd", "TooLarge"]),
                new FunctionObligations("Sign", 1, 2, [], []),
                new FunctionObligations("Unverified", 0, 1, [], []),
            ],
            obligations,
            ObligationsComparer.Instance);
        Assert.Equal(
            [
                "Happy paths 1/1 · Rejections 2/2",
                "Happy paths 1/1 · Rejections 1/3 (missing: Odd, TooLarge)",
                "Happy paths 1/2",
                "Happy paths 0/1",
            ],
            obligations.Select(o => o.Summary));
        Assert.Equal([true, false, false, false], obligations.Select(o => o.IsMet));
    }

    [Fact]
    public void ExtraHappyRows_AreCappedAtTheRequirement()
    {
        var obligations = new FunctionObligations("F", HappyPathRows: 4, RequiredHappyPaths: 2, [], []);

        Assert.Equal("Happy paths 2/2", obligations.Summary);
        Assert.True(obligations.IsMet);
    }

    [Fact]
    public void AnExtern_HasNoObligations()
    {
        var module = TrulicParser.Parse("""
            extern module Test.Host impl "Host.impl.cs"

            public extern Hash(data: Bytes): Bytes
              because "the BCL digest is deterministic"
            """);

        Assert.Empty(ContractValidator.ObligationsOf(module, [module]));
    }

    private sealed class ObligationsComparer : IEqualityComparer<FunctionObligations>
    {
        public static readonly ObligationsComparer Instance = new();

        public bool Equals(FunctionObligations? x, FunctionObligations? y) =>
            x is not null && y is not null
            && x.Function == y.Function
            && x.HappyPathRows == y.HappyPathRows
            && x.RequiredHappyPaths == y.RequiredHappyPaths
            && x.Rejections.SequenceEqual(y.Rejections)
            && x.Missing.SequenceEqual(y.Missing);

        public int GetHashCode(FunctionObligations obj) => obj.Function.GetHashCode(StringComparison.Ordinal);
    }
}
