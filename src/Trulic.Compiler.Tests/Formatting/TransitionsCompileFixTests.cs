using Trulic.Compiler.Analysis;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// <c>trulic compile fix</c> over the retired <c>transitions</c> spellings
/// (#744). The fix is the verify-grammar rewriter followed by the formatter:
/// the rewriter turns a row that rejects the retired injected member into
/// <c>rejects NotAllowed</c>, and the formatter prints the retired keyword as
/// one <c>never</c> line per claim, drops <c>()</c> and an empty
/// <c>with { }</c>, and prints a block of one arrow in the one-line form. Each
/// output is pinned whole, and a second run changes nothing.
/// </summary>
public class TransitionsCompileFixTests
{
    private static string Fix(string source)
    {
        var rewritten = VerifyGrammarRewriter.Rewrite(source);
        Assert.NotNull(rewritten.Output);
        return Formatter.FormatOrThrow(rewritten.Output!, new FormattingOptions(100, IndentStyle.Spaces2));
    }

    private static void AssertFixedAndIdempotent(string source, string expected)
    {
        var fixedOnce = Fix(source);
        Assert.Equal(expected, fixedOnce);
        Assert.Equal(fixedOnce, Fix(fixedOnce));
    }

    [Fact]
    public void RetiredSpellings_AreRewritten_ToTheCurrentGrammar()
    {
        AssertFixedAndIdempotent($$"""
            module M

            union Status {
              Draft
              Active
              Shipped
            }

            error OrderError {
              Refused
            }

            shape Order {
              Status: Status

              example Shipped {
                Status: Status.Shipped
              }

              transitions on Status {
                Ship() {
                  Draft => Shipped
                    with { }
                }
                Activate(note: String) {
                  Draft => Active
                    check note != "" rejects OrderError.Refused
                }
                {{RetiredTransitionSpellings.Forbidden}} Shipped => Draft because "audit"
                {{RetiredTransitionSpellings.Forbidden}} {
                  Active => Draft
                  [Shipped, Active] => Active
                }

                verify "refusals" {
                  Ship(Order.Shipped) rejects {{RetiredTransitionSpellings.InjectedMember}}
                  Activate(Order.Shipped, "x") rejects OrderError.{{RetiredTransitionSpellings.InjectedMember}}
                }
              }
            }

            """, """
            module M

            union Status {
              Draft
              Active
              Shipped
            }

            error OrderError {
              Refused
            }

            shape Order {
              Status: Status

              example Shipped {
                Status: Status.Shipped
              }

              transitions on Status {
                Ship: Draft => Shipped
                Activate(note: String): Draft => Active
                  check note != "" rejects OrderError.Refused
                never Shipped => Draft because "audit"
                never Active => Draft
                never [Shipped, Active] => Active

                verify "refusals" {
                  Ship(Order.Shipped) rejects NotAllowed
                  Activate(Order.Shipped, "x") rejects NotAllowed
                }
              }
            }

            """);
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

        """;

    [Fact]
    public void ACommentAfterANeverClaim_StaysOnItsLine()
    {
        AssertFixedAndIdempotent(
            Machine("    never Shipped => Draft because \"audit\" // after the claim"),
            Machine("    never Shipped => Draft because \"audit\"  // after the claim"));
    }

    [Fact]
    public void ACommentAfterARetiredClaim_StaysOnTheNeverLine()
    {
        AssertFixedAndIdempotent(
            Machine($"    {RetiredTransitionSpellings.Forbidden} Shipped => Draft because \"audit\" // after the claim"),
            Machine("    never Shipped => Draft because \"audit\"  // after the claim"));
    }

    [Fact]
    public void ACommentAfterARetiredBlockHeader_MovesToTheFirstNeverLine()
    {
        AssertFixedAndIdempotent(
            Machine(
                $"    {RetiredTransitionSpellings.Forbidden} {{ // the audit trail\n"
                + "      Shipped => Draft because \"audit\"\n"
                + "      Active => Draft // second\n"
                + "    }"),
            Machine(
                "    never Shipped => Draft because \"audit\"  // the audit trail\n"
                + "    never Active => Draft  // second"));
    }
}
