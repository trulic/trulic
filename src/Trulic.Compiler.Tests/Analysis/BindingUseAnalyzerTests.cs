using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>A binding that nothing reads, and a <c>let</c> that binds a name already in scope (ADR-0057).</summary>
public sealed class BindingUseAnalyzerTests
{
    private const string Status = """
        module Test.Use

        union OrderStatus {
          Draft
          Paid
          Closed(Reason: String)
        }

        """;

    private static Diagnostic[] All(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics];

    private static string[] Reports(string source) =>
        [.. All(source).Select(d => $"{d.Code} {d.Severity} {d.Location.Line}:{d.Location.Column}+{d.Length} {d.Message}")];

    [Fact]
    public void AMisspelledCase_IsAnError_ThatNamesTheCase_AndItsFixWritesIt()
    {
        var source = Status + """
            pure IsPaid(s: OrderStatus): Boolean
              verify "paid" {
                (OrderStatus.Paid) == true
              }
            {
              return match s {
                Draft => false
                padi => true
              }
            }
            """;

        Assert.Equal(
            ["TRULIC2202 Error 15:5+4 `padi` is never read, so it matches every `OrderStatus`; did you mean the variant `Paid`? Write `_` to match any value"],
            Reports(source));
        var fix = Assert.Single(All(source)).Fix!;
        Assert.Equal("Write `Paid`", fix.Title);
        Assert.Equal((new SourceLocation(15, 5), new SourceLocation(15, 9), "Paid"),
            Assert.Single(fix.Changes) is var change ? (change.Start, change.End, change.Replacement) : default);
    }

    [Fact]
    public void AnUnreadBinderWhereACaseCanStand_WithNoNearCase_IsAnError_WhoseFixWritesTheWildcard()
    {
        var source = Status + """
            pure IsDraft(s: OrderStatus): Boolean
              verify "draft" {
                (OrderStatus.Draft) == true
              }
            {
              return match s {
                Draft => true
                other => false
              }
            }
            """;

        Assert.Equal(
            ["TRULIC2202 Error 15:5+5 `other` is never read, so it matches every `OrderStatus`; write a case, or `_` to match any value"],
            Reports(source));
        Assert.Equal("Write `_`", Assert.Single(All(source)).Fix!.Title);
    }

    /// <summary>A binder after a case, or over a field that has no cases, cannot be a misspelled case.</summary>
    [Fact]
    public void AnUnreadBinderThatCannotBeACase_IsAWarning()
    {
        var source = Status + """
            pure Rank(s: OrderStatus): Integer
              verify "rank" {
                (OrderStatus.Paid) == 1
              }
            {
              return match s {
                Paid p => 1
                Closed(reason) => 2
                _ => 0
              }
            }
            """;

        Assert.Equal(
            [
                "TRULIC2203 Warning 14:10+1 `p` is never read; the pattern before it matches without a name, so remove `p`",
                "TRULIC2203 Warning 15:12+6 `reason` is never read; write `_` to match without a name",
            ],
            Reports(source));
    }

    [Fact]
    public void ABindingThatOnlyAnUnreadLetReads_IsUnreadToo()
    {
        Assert.Equal(
            [
                "TRULIC2204 Warning 3:20+1 `b` is read only by `c`, which has no effect; remove the parameter, or name it `_b` to keep it",
                "TRULIC2203 Warning 8:7+1 `c` is never read; remove the `let`, or name it `_c` to keep it",
            ],
            Reports("""
                module Test.Use

                pure F(a: Integer, b: Integer): Integer
                  verify "f" {
                    (a: 1, b: 2) == 1
                  }
                {
                  let c = b * 2
                  return a
                }
                """));
    }

    [Fact]
    public void ANameThatStartsWithAnUnderscore_OptsOut()
    {
        Assert.Empty(Reports(Status + """
            pure F(s: OrderStatus, _unused: Integer): Integer
              verify "f" {
                (OrderStatus.Draft, 1) == 0
              }
            {
              let _kept = 1
              return match s {
                Closed(_reason) => 1
                _ => 0
              }
            }
            """));
    }

    [Theory]
    [InlineData("let n = n + 1", "`n` is already bound by the parameter `n`")]
    [InlineData("let m = n\n  let m = m + 1", "`m` is already bound by the `let` at 8:7")]
    [InlineData("let n = [1].sum(n => n)", "`n` is already bound by the parameter `n`")]
    public void ALetThatBindsANameInScope_IsAnError_ThatNamesTheEarlierBinding(string lets, string bound)
    {
        var source = $$"""
            module Test.Use

            pure F(n: Integer): Integer
              verify "f" {
                (1) == 2
              }
            {
              {{lets}}
              return n
            }
            """;

        var error = Assert.Single(All(source), d => d.Code == DiagnosticCodes.RepeatedBinding);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal($"{bound}; a `let` cannot bind a name that is in scope, so give this value its own name", error.Message);
    }

    [Fact]
    public void ALetThatBindsAPatternsName_IsAnError_ThatNamesThePattern()
    {
        var error = Assert.Single(All(Status + """
            pure F(s: OrderStatus): Integer
              verify "f" {
                (OrderStatus.Closed("x")) == 1
              }
            {
              return match s {
                Closed(r) => {
                  let r = r.Length
                  return r
                }
                _ => 0
              }
            }
            """), d => d.Code == DiagnosticCodes.RepeatedBinding);
        Assert.Equal("`r` is already bound by the pattern at 14:12; a `let` cannot bind a name that is in scope, so give this value its own name", error.Message);
    }

    /// <summary>An arrow reads a fact head's binder, and a source's, as a parameter of its root; that read is the
    /// binder's.</summary>
    [Fact]
    public void ABinderThatAnArrowReads_IsRead()
    {
        Assert.Empty(Reports("""
            module Test.Use

            union Ev {
              Captured(Amount: Integer)
            }

            union Status {
              Draft
              Held(Amount: Integer)
              Paid
            }

            shape Order {
              Status: Status
              Last: Integer

              transitions on Status {
                init { Status: Draft, Last: 0 }

                Release: Held(amount) => Paid with { Last: amount }

                Ev {
                  Captured c {
                    Draft => Held(c.Amount)
                    _ => unchanged
                  }
                }

                verify "rows" {
                  [Ev.Captured(5)] is { Status: Held(5) }
                }
              }
            }
            """).Where(r => r.Contains("TRULIC22", System.StringComparison.Ordinal)));
    }

    [Fact]
    public void ABinderThatSpellsACase_IsAnError_AndItsFixWritesTheCase()
    {
        var source = Status + """
            pure IsDraft(s: OrderStatus): Boolean
              verify "draft" {
                (OrderStatus.Draft) == true
              }
            {
              return match s {
                draft => draft == OrderStatus.Draft
              }
            }
            """;

        var error = Assert.Single(All(source));
        Assert.Equal((DiagnosticCodes.BinderSpellsCase, DiagnosticSeverity.Error, new SourceLocation(14, 5), 5),
            (error.Code, error.Severity, error.Location, error.Length));
        Assert.Equal("Write `Draft`", error.Fix!.Title);
    }
}
