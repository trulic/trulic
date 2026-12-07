using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.Formatting;

public class TransitionFormattingTests
{
    private static void AssertFixedAndIdempotent(string source, string expected)
    {
        var options = new FormattingOptions(100, IndentStyle.Spaces2);
        var formatted = Formatter.Format(source, options);
        Assert.Equal(expected, formatted.Output);
        Assert.Equal(expected, Formatter.Format(expected, options).Output);
    }

    [Fact]
    public void ABlockOfSeveralArrows_StaysABlock_AndAOneLineArrowStaysOneLine()
    {
        const string current = """
            module M

            union Door {
              Open
              Shut

              transitions {
                init Shut

                Close: Open => Shut

                Toggle {
                  Open => Shut
                  Shut => Open
                }

                Knock: [Open, Shut] => unchanged
                never ever Shut => Shut

                verify "closing" {
                  Close(Open) == Shut
                }
              }
            }

            """;
        AssertFixedAndIdempotent(current, current);
    }

    [Fact]
    public void ABlockOfOneArrow_WithACommentInside_KeepsTheBlock()
    {
        // The one-line form has no place for a comment between the head and
        // the arrow, so the fix keeps the block rather than drop the comment.
        const string current = """
            module M

            union Door {
              Open
              Shut

              transitions {
                Close {
                  // the latch must hold
                  Open => Shut
                }
              }
            }

            """;
        AssertFixedAndIdempotent(current, current);
    }

    private static string Machine(string claims) => $$"""
        module M

        union Status {
          Draft
          Active
          Shipped

          transitions {
            Ship: Draft => Shipped
        {{claims}}
          }
        }

        """.ReplaceLineEndings("\n");

    [Fact]
    public void ACommentAfterANeverClaim_StaysOnItsLine()
    {
        AssertFixedAndIdempotent(
            Machine("    never Shipped => Draft because \"audit\" // after the claim"),
            Machine("    never Shipped => Draft because \"audit\"  // after the claim"));
    }

    [Fact]
    public void ARowOfFactsWrittenWithIs_KeepsItsKeyword()
    {
        const string source = """
            module Exp.IsRow

            union Ev {
              Ping
            }

            union S {
              A
              B

              transitions {
                init A
                Ev {
                  Ping: A => B when true
                  Ping: _ => unchanged
                }

                verify "rows" {
                  [Ev.Ping] is B
                  [Ev.Ping] from B is B
                }
              }
            }

            """;
        AssertFixedAndIdempotent(source, source);
    }
}
