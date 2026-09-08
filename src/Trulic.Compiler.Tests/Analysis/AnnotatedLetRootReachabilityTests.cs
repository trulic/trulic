using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2099 pairs an annotated <c>let</c> with its declared type by REFERENCE
/// identity on the initializer node. That would go stale in a code root the
/// binder walk reconstructs — <c>SelfFieldNormalizer.Normalize</c> rebuilds any
/// root referencing <c>self</c>.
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

    /// <summary>Every diagnostic a fixture produces, rendered
    /// <c>CODE@line:column [severity]</c> and ordered by position so the
    /// comparison is deterministic. The WHOLE set is asserted, not a filtered
    /// subset: these fixtures are the evidence for not writing a fix, so an
    /// independent error silently disappearing — or the load-bearing one moving
    /// to another token — has to fail here.</summary>
    private static List<string> Rendered(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column} [{d.Severity}]")
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

    private static string MessageOf(string source, string code) =>
        Assert.Single(
            SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == code).Message;

    private static Trulic.Compiler.Syntax.ParseException ParseFailure(string source)
    {
        var ex = Record.Exception(() => TrulicParser.Parse(source));
        return Assert.IsType<Trulic.Compiler.Syntax.ParseException>(ex);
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
        var source = Preamble + """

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
            """;

        Assert.Equal(
            [
                "TRULIC2011@17:3 [Warning]",
                "TRULIC2050@21:25 [Error]",
                "TRULIC2099@22:28 [Error]",
                "TRULIC3001@18:5 [Error]",
            ],
            Rendered(source));

        Assert.Equal(
            "This match is used as an expression, so every arm must have an expression body, but this "
            + "arm's body is a block. Block- and statement-bodied arms are only allowed where the match "
            + "is used as a statement.",
            MessageOf(source, DiagnosticCodes.NonExpressionMatchArm));

        // Worth stating plainly: the annotated-let pairing DOES fire here
        // (TRULIC2099@22:28), so the miss the note predicted is narrower than
        // supposed. The conclusion does not rest on that — this program is
        // refused by TRULIC2050 either way — but it must not silently change.
        Assert.Equal(
            "Value 'Nix' is a variant of 'Other', not of 'Lvl' — the declared union of the annotated "
            + "binding 's'. The value can never be a 'Lvl'; use a variant of 'Lvl'.",
            MessageOf(source, DiagnosticCodes.ForeignUnionVariantValue));
    }

    [Fact]
    public void IfExpressionBranch_CannotContainAStatement()
    {
        // The second half: an if-EXPRESSION branch parses an expression, so a
        // `let` there is a parse error rather than a silently unchecked site.
        var failure = ParseFailure(Preamble + """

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
            """);

        // Pinned whole, the way the parser's message snapshots are: a recovery
        // change that blames a different token fails here rather than leaving
        // this proof resting on a substring.
        Assert.Equal("expected an expression, found `let`", failure.Message);
        Assert.Equal(21, failure.Line);
        Assert.Equal(13, failure.Column);
    }

    [Fact]
    public void CheckCondition_CannotBeABlock()
    {
        // The other self-capable root kind: a shape / entity check condition and
        // its rejects expression are expressions, so neither can hold a `let`.
        var failure = ParseFailure(Preamble + """

            shape Doc {
              Level: Lvl

              check {
                let s: Lvl = Other.Nix;
                Level == s
              } rejects Other.Nix
            }
            """);

        Assert.Equal("expected an expression, found `{`", failure.Message);
        Assert.Equal(16, failure.Line);
        Assert.Equal(9, failure.Column);
    }

    [Fact]
    public void SelfReadInATransitionArrow_IsLegalAndStillHoldsNoBlock()
    {
        // Why function bodies stay unnormalized: the roots that reference
        // `self` are expression positions, so an author who writes the receiver
        // out reaches the same positions the rewrite does — and no block.
        // `TransitionEmitter` names the entry method's first parameter `self`,
        // and `TransitionTargetPayloadScopeTests` runs the read in all three
        // arrow positions.
        var source = Preamble + """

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
            """;

        Assert.Equal(
            [
                "TRULIC2011@17:3 [Warning]",
                "TRULIC3001@18:5 [Error]",
            ],
            Rendered(source));

        // The same root with a `let` in it is a parse failure, which is the
        // half this file exists to hold. `IfExpressionBranch_CannotContainAStatement`
        // pins the message; here the point is that the `self` spelling does not
        // open a block position the bare spelling closes.
        Assert.Equal(
            "expected an expression, found `let`",
            ParseFailure(source.Replace(
                "if (self.Level == Lvl.Low) { Lvl.High }",
                "if (self.Level == Lvl.Low) { let s: Lvl = Lvl.High; s; }")).Message);
    }
}
