using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The layout the formatter gives a function's verification (ADR-0073): a block of one row prints on one line
/// exactly when the whole line fits the width, on every owner of a block; any other block keeps one row on each
/// line; and a function without clauses opens its body on the signature line.
/// </summary>
public class VerificationLayoutFormatTests
{
    private static string Fmt(string src, int width = 100) =>
        Formatter.Format(src, new FormattingOptions(width, IndentStyle.Spaces2)).Output
            ?? throw new InvalidOperationException("the fixture does not format");

    private const string CompactLine = "  verify \"a label long enough to make this the widest line\" { (1) == 1 }";

    private static string Function(string verification) =>
        "module M\n\npure F(n: Integer): Integer {\n  return n\n\n" + verification + "\n}\n";

    [Fact]
    public void AOneRowBlock_PrintsOnOneLine_OnlyWhenTheWholeLineFits()
    {
        var compact = Function(CompactLine);
        var broken = Function("  verify \"a label long enough to make this the widest line\" {\n    (1) == 1\n  }");

        Assert.Equal(compact, Fmt(broken, CompactLine.Length));
        Assert.Equal(broken, Fmt(compact, CompactLine.Length - 1));
        Assert.Equal(compact, Fmt(Fmt(compact, CompactLine.Length), CompactLine.Length));
        Assert.Equal(broken, Fmt(Fmt(broken, CompactLine.Length - 1), CompactLine.Length - 1));
    }

    /// <summary>The rule reads the printed row: a row written over lines joins one line when it fits, and the
    /// second run keeps that line, which a rule on the source lines would undo.</summary>
    [Fact]
    public void ARowWrittenOverLines_JoinsTheOneLineBlock()
    {
        var compact = Function("  verify \"m\" { (1) == 1 }");

        Assert.Equal(compact, Fmt(Function("  verify \"m\" {\n    (1)\n      == 1\n  }")));
        Assert.Equal(compact, Fmt(compact));
    }

    [Theory]
    [InlineData("  verify \"two rows\" {\n    (1) == 1\n    (2) == 2\n  }")]
    [InlineData("  verify \"a comment\" {\n    (1) == 1  // the identity\n  }")]
    [InlineData("  verify \"a leading comment\" {\n    // the identity\n    (1) == 1\n  }")]
    [InlineData("  verify \"a law\" forall (n) {\n    (n) == n\n  }")]
    public void AnyOtherBlock_KeepsOneRowOnEachLine(string verification)
    {
        var source = Function(verification);

        Assert.Equal(source, Fmt(source));
    }

    [Fact]
    public void EveryOwnerOfABlock_PrintsItsOneRowBlockOnOneLine()
    {
        const string source = """
            module M

            error Bad {
              Invalid
            }

            type Positive: Integer
              check value > 0 rejects Bad.Invalid
              verify "boundary" {
                (1) == 1
              }

            union Door {
              Open
              Closed

              transitions {
                init Open
                Close: Open => Closed

                verify "closes" {
                  Close(Open) == Closed
                }
              }
            }

            """;

        Assert.Equal("""
            module M

            error Bad {
              Invalid
            }

            type Positive: Integer
              check value > 0 rejects Bad.Invalid
              verify "boundary" { (1) == 1 }

            union Door {
              Open
              Closed

              transitions {
                init Open
                Close: Open => Closed

                verify "closes" { Close(Open) == Closed }
              }
            }

            """, Fmt(source));
    }

    [Fact]
    public void ABodyOpensOnTheSignatureLine_OnlyWithoutClauses()
    {
        const string source = """
            module M

            error Bad {
              Invalid
            }

            pure Plain(n: Integer): Integer
            {
              return n
            }

            pure Checked(n: Integer): Integer rejects Bad
            {
              if (n < 0) {
                reject Bad.Invalid
              }
              return n

              verify "checks" {
                (1) == 1
                (-1) rejects Bad.Invalid
              }
            }

            """;

        Assert.Equal("""
            module M

            error Bad {
              Invalid
            }

            pure Plain(n: Integer): Integer {
              return n
            }

            pure Checked(n: Integer): Integer
              rejects Bad
            {
              if (n < 0) {
                reject Bad.Invalid
              }
              return n

              verify "checks" {
                (1) == 1
                (-1) rejects Bad.Invalid
              }
            }

            """, Fmt(source));
    }
}
