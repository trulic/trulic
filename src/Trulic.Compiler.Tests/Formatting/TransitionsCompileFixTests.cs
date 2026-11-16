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

        """.ReplaceLineEndings("\n");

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

    /// <summary>
    /// A two-field state entered positionally (<c>=&gt; Checking(rid, n)</c>,
    /// TRULIC2067) is fixed to the record form, and the fixed program
    /// compiles (#744; local review N5 of c90d0c02): a target written
    /// <c>Checking { Rid: rid, Nights: n }</c> enters <c>Checking</c>, as the
    /// row's expected value of that form is the state. The fix never writes
    /// code the next compile refuses. The fixer rewrites only a bare call
    /// (D45): a target written under its owner, <c>Room.Checking(rid, n)</c>,
    /// keeps its TRULIC2067 and is left to its author.
    /// </summary>
    [Theory]
    [InlineData("Checking(rid, n)", true)]
    [InlineData("Room.Checking(rid, n)", false)]
    public void ATwoFieldPositionalTarget_IsFixedToTheRecordForm_WhichCompiles(string target, bool rewrites)
    {
        var source = $$"""
            module M

            union Room {
              Free
              Booking(Rid: Integer)
              Checking(Rid: Integer, Nights: Integer)

              transitions {
                init Free
                Book(rid: Integer): Free => Booking(rid)
                Check(n: Integer): Booking(rid) => {{target}}
                Leave: Checking { Rid: _, Nights: _ } => Free

                verify "v" {
                  Book(Free, 7) == Booking(7)
                  Check(Booking(7), 2) == Checking { Rid: 7, Nights: 2 }
                  Leave(Checking { Rid: 7, Nights: 2 }) == Free
                }
              }
            }
            """;
        Assert.Contains(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.PositionalVariantConstruction);

        if (!rewrites)
        {
            Assert.Equal(source, VerifyGrammarRewriter.Rewrite(source).Output);
            return;
        }
        var fixedOnce = Fix(source);
        Assert.Contains("=> " + target.Replace("(rid, n)", " { Rid: rid, Nights: n }", StringComparison.Ordinal), fixedOnce, StringComparison.Ordinal);
        Assert.Equal(fixedOnce, Fix(fixedOnce));
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(fixedOnce)]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    /// <summary>
    /// <c>compile fix</c> keeps a row of facts' <c>is</c> (#744; local
    /// review N6, repro e15): it rewrote <c>[Ev.Ping] is B</c> to
    /// <c>[Ev.Ping] == B</c>.
    /// </summary>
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
