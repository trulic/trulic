using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2099 pairs an annotated <c>let</c> with its declared type by REFERENCE
/// identity on the initializer node. That would go stale in a code root the
/// binder walk reconstructs — <c>SelfFieldNormalizer.Normalize</c> rebuilds any
/// root referencing <c>self</c> — which a reviewer flagged twice as a possible
/// silent miss.
///
/// <para>It is unreachable, and this file is the measurement rather than the
/// argument. A <c>LetStatement</c> exists only inside a <c>Block</c>, and
/// <c>ParseBlockInternal</c> — the only producer of one — is reachable from
/// exactly three positions: a function body, a projection <c>when</c> handler
/// body, and a match-arm body (plus if-STATEMENT branches nested inside those).
/// The roots that can reference <c>self</c> are all EXPRESSION positions, where
/// a block cannot legally appear. Each half is asserted below, so a grammar
/// change that admits a block into an expression root fails here instead of
/// silently re-opening the gap.</para>
/// </summary>
public class AnnotatedLetRootReachabilityTests
{
    private const string Preamble = """
        module M
        union Ev {
          Reset
          Bump
        }
        union Lvl {
          Low
          High
        }
        union Other {
          Nix
        }
        """;

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static string ParseError(string source)
    {
        var ex = Record.Exception(() => TrulicParser.Parse(source));
        Assert.NotNull(ex);
        return ex!.Message;
    }

    [Fact]
    public void AnnotatedLetInAFunctionBody_IsCheckedNormally()
    {
        // The control. A function body is a Block, carries no `self`, is never
        // normalized — and the pairing fires. Without this the assertions below
        // could all pass on a rule that checks nothing.
        var diag = Assert.Single(
            Analyze(Preamble + """

                pure Make(flag: Boolean): Integer {
                  let s: Lvl = Other.Nix;
                  return 1;
                }
                """),
            d => d.Code == DiagnosticCodes.ForeignUnionVariantValue);
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Lvl' — the declared union of the annotated "
            + "binding 's'. The value can never be a 'Lvl'; use a variant of 'Lvl'.",
            diag.Message);
        Assert.Equal(14, diag.Location.Line);
    }

    [Fact]
    public void BlockBodiedArm_InAnExpressionPositionMatch_IsRefused()
    {
        // The first half of unreachability: a match-arm body IS a block, but not
        // where the match is an expression — and every self-capable root is an
        // expression position. A transition arrow's `with`-update value is one.
        Assert.Contains(
            Analyze(Preamble + """

                shape Doc {
                  State: Ev
                  Level: Lvl

                  transitions on State {
                    Go(pick: Ev) {
                      Reset => Bump
                        with { Level: match pick {
                            Ev.Reset => {
                              let s: Lvl = Other.Nix;
                              s;
                            }
                            _ => Lvl.Low
                          } }
                    }
                  }
                }
                """),
            d => d.Code == DiagnosticCodes.NonExpressionMatchArm);
    }

    [Fact]
    public void IfExpressionBranch_CannotContainAStatement()
    {
        // The second half: an if-EXPRESSION branch parses an expression, so a
        // `let` there is a parse error rather than a silently unchecked site.
        Assert.Contains(
            "found `let`",
            ParseError(Preamble + """

                shape Doc {
                  State: Ev
                  Level: Lvl

                  transitions on State {
                    Go() {
                      Reset => Bump
                        with { Level: if (Level == Lvl.Low) {
                            let s: Lvl = Other.Nix;
                            s;
                          } else {
                            Lvl.High;
                          } }
                    }
                  }
                }
                """),
            StringComparison.Ordinal);
    }

    [Fact]
    public void CheckCondition_CannotBeABlock()
    {
        // The other self-capable root kind: a shape / entity check condition and
        // its rejects expression are expressions, so neither can hold a `let`.
        Assert.Contains(
            "found `{`",
            ParseError(Preamble + """

                shape Doc {
                  Level: Lvl

                  check {
                    let s: Lvl = Other.Nix;
                    Level == s
                  } rejects Other.Nix
                }
                """),
            StringComparison.Ordinal);
    }

    [Fact]
    public void SelfIsNotAWritableIdentifier_InATransitionArrow()
    {
        // Why function bodies stay unnormalized: `self` is the rewriter's
        // vocabulary, not the author's, so a root the author can put a block in
        // never references it.
        Assert.Contains(
            Analyze(Preamble + """

                shape Doc {
                  State: Ev
                  Level: Lvl

                  transitions on State {
                    Go() {
                      Reset => Bump
                        with { Level: if (self.Level == Lvl.Low) { Lvl.High } else { Lvl.Low } }
                    }
                  }
                }
                """),
            d => d.Code == DiagnosticCodes.UndefinedSymbol);
    }
}
