using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>A function check names a rejection that the function's <c>rejects</c> clause carries, and a caller
/// handles or declares it (ADR-0069).</summary>
public sealed class DeclaredCheckRejectionTests
{
    private const string Lib = """
        module P.Lib

        error E { Low }

        error Other { High }
        """;

    private static string[] Errors(params string[] sources) =>
        [.. SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message} | {d.Help}")];

    private static string Checked(string clause, string head, string imports = "", string rows = "(0) rejects E.Low") => $$"""
        module P.App
        {{imports}}
        error E { Low }

        type Positive: Integer check value > 0 rejects NonPositive("must be positive")

        pure F(n: Integer): Integer
          {{clause}}
          check n > 0 rejects {{head}}
        {
          return n

          verify "f" {
            (1) == 1
            {{rows}}
          }
        }
        """;

    [Theory]
    [InlineData("E.Low", "Declare `rejects E.Low`.")]
    [InlineData("Low", "Declare `rejects E.Low`.")]
    [InlineData("Positive.NonPositive", "Declare `rejects Positive.NonPositive`.")]
    [InlineData("Nope", "Declare `Nope` in an error, and declare a `rejects` clause that names that error.")]
    public void ACheckWithoutAClause_IsRefusedAtItsHead(string head, string help)
    {
        Assert.Equal(
            [$"TRULIC3004 9:23 Rejection '{head}' in function 'F' is carried by no channel: the function declares no `rejects` clause | {help}"],
            Errors(Checked("", head)));
    }

    [Theory]
    [InlineData("rejects E", "E.Low")]
    [InlineData("rejects E.Low", "Low")]
    [InlineData("rejects Positive.NonPositive", "Positive.NonPositive")]
    public void ACheckUnderAClauseThatCarriesIt_IsClean(string clause, string head)
    {
        var row = head == "Positive.NonPositive" ? "(0) rejects Positive.NonPositive" : "(0) rejects E.Low";
        Assert.Empty(Errors(Checked(clause, head, rows: row)));
    }

    /// <summary>An imported error is declared through its import; an owner that the import list leaves out keeps its
    /// import diagnostic, with or without the clause.</summary>
    [Theory]
    [InlineData("import P.Lib as L", "rejects L.E", "L.E.Low", new string[0])]
    [InlineData("import P.Lib { Other }", "rejects E", "E.Low", new[] { "TRULIC2001 5:11 Type 'E' is not defined in this module; `P.Lib` declares it: add `E` to `import P.Lib { Other }` | " })]
    [InlineData("import P.Lib { Other }", "", "E.Low", new[] { "TRULIC2001 6:23 Rejection 'E.Low' in function 'F' names 'E', which is not a declared error type. | " })]
    public void AnImportedRejection_IsDeclaredThroughItsImport(string imports, string clause, string head, string[] expected)
    {
        var app = $$"""
            module P.App
            {{imports}}

            pure F(n: Integer): Integer
              {{clause}}
              check n > 0 rejects {{head}}
            {
              return n

              verify "f" {
                (1) == 1
                (0) rejects {{head}}
              }
            }
            """;
        Assert.Equal(expected, Errors(Lib, app));
    }

    /// <summary>An error private to another module stays private to a check, with or without the clause.</summary>
    [Theory]
    [InlineData("", new[] { "TRULIC2176 6:23 'E' is private to module 'P.Lib': another module cannot use it | only 'P.Lib' reaches `E`; drop `private` from its declaration to use it here" })]
    [InlineData("rejects L.E", new[] { "TRULIC2176 5:11 'E' is private to module 'P.Lib': another module cannot use it | only 'P.Lib' reaches `E`; drop `private` from its declaration to use it here" })]
    public void APrivateRejection_IsRefusedAsPrivate(string clause, string[] expected)
    {
        var app = $$"""
            module P.App
            import P.Lib as L

            pure F(n: Integer): Integer
              {{clause}}
              check n > 0 rejects L.E.Low
            {
              return n

              verify "f" {
                (1) == 1
                (0) rejects L.E.Low
              }
            }
            """;
        var actual = Errors(Lib.Replace("error E", "private error E", StringComparison.Ordinal), app);
        Assert.Equal(expected, actual);
    }

    private const string Callee = """
        module Review.Check

        error E { Invalid }

        pure Check(n: Integer): Integer
          rejects E
          check n > 0 rejects E.Invalid
        {
          return n

          verify "valid" {
            (1) == 1
            (0) rejects E.Invalid
          }
        }

        """;

    /// <summary>The caller of #1805: it can no longer promise success over a call that rejects.</summary>
    [Fact]
    public void ADirectCallerThatDeclaresNothing_IsTRULIC2027()
    {
        Assert.Equal(
            ["TRULIC2027 16:1 Function 'Caller' calls 'Check' which rejects 'E', but 'Caller' does not declare a rejects clause | "],
            Errors(Callee + """
                pure Caller(n: Integer): Integer
                {
                  return Check(n)

                  verify "ok" {
                    (1) == 1
                  }
                }
                """));
    }

    [Theory]
    [InlineData("rejects E", "(0) rejects E.Invalid", "return Check(n)")]
    [InlineData("", "(0) == 0", "return match Check(n) {\n    Invalid => 0\n    v => v\n  }")]
    public void ADirectCallerThatDeclaresOrHandlesTheRejection_IsClean(string clause, string zero, string body)
    {
        Assert.Empty(Errors(Callee + $$"""
            pure Caller(n: Integer): Integer
              {{clause}}
            {
              {{body}}

              verify "ok" {
                (1) == 1
                {{zero}}
              }
            }
            """));
    }

    private const string Division = """
        module Review.Lambda

        error MathError { DivideByZero }

        pure SafeDiv(a: Integer, b: Integer): Rational
          rejects MathError
          check b != 0 rejects MathError.DivideByZero
        {
          return a / b

          verify "divides" {
            (a: 10, b: 2) == 5
            (a: 10, b: 0) rejects MathError.DivideByZero
          }
        }

        """;

    /// <summary>A callback has no channel for a rejection, so a lambda handles the call in place (ADR-0060).</summary>
    [Fact]
    public void ALambdaThatPassesTheRejectionOn_IsTRULIC2139()
    {
        var errors = Errors(Division + """
            pure Scale(xs: List<Integer>): List<Rational>
              rejects MathError
            {
              return xs.map(x => SafeDiv(10, x))

              verify "scales" {
                ([2, 5]) == [5, 2]
                ([0]) rejects MathError.DivideByZero
              }
            }
            """);
        Assert.Equal(
            ["TRULIC2139 19:22 Function 'Scale' calls 'SafeDiv' (which rejects 'MathError') in a lambda body, which runs only on some paths; "
                + "a callback runs once per element, or not at all, and has no channel for the effect; handle the rejection with a `match` on the call | "],
            errors);
    }

    [Fact]
    public void ALambdaThatHandlesTheRejection_IsClean()
    {
        Assert.Empty(Errors(Division + """
            pure Scale(xs: List<Integer>): List<Rational>
            {
              return xs.map(x => match SafeDiv(10, x) {
                DivideByZero => 0,
                q => q
              })

              verify "scales" {
                ([2, 5]) == [5, 2]
                ([0, 5]) == [0, 2]
              }
            }
            """));
    }
}
