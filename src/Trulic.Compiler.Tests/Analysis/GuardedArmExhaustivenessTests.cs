using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #587: a guarded arm never discharges exhaustiveness. When the guard is false
/// no arm matches, and the emitted C# falls into the fallback the emitter
/// synthesises whenever the source has no unguarded <c>_</c>:
/// <c>throw new InvalidOperationException("Non-exhaustive match")</c>. Both
/// match shapes reach it — the expression form via a trailing <c>_ =&gt;</c> arm,
/// the statement form via a <c>default:</c> label — so neither quietly falls out
/// of the block; both throw the same defined host exception with no Trulic
/// diagnostic behind it. TRULIC2097 makes that shape a compile error.
/// <para>
/// Where a test pins TRULIC2097 itself, its guard reads a <c>String</c>
/// (<c>p == "y"</c>). The guard-cover proof cannot state a String, so
/// TRULIC2097 keeps the match; a guard over numbers or Booleans goes to the
/// proof instead (#605).
/// </para>
/// </summary>
public class GuardedArmExhaustivenessTests
{
    /// <summary>
    /// Runs the MODULE-level entry point — the one <c>SemanticAnalyzer</c> uses,
    /// which walks every code root. A per-declaration overload taking
    /// <c>Declarations.OfType&lt;FunctionDecl&gt;().First()</c> would silently
    /// analyze the wrong function in any fixture with a helper declared first,
    /// making the test vacuous.
    /// </summary>
    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return TransitionAnalyzer.CheckMatchExhaustiveness(module, symbols);
    }

    private static List<Diagnostic> GuardedArmErrors(string source) =>
        Analyze(source).Where(d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch).ToList();

    // -----------------------------------------------------------------------
    // The issue repro
    // -----------------------------------------------------------------------

    [Fact]
    public void GuardedWildcardFinalArm_BooleanSubject_ProducesTRULIC2097()
    {
        // The exact shape from #587. Analysis accepted it; the emitted
        // switch expression threw at runtime when `p` was not "y".
        var diag = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            pure Pick(n: Boolean, p: String): Integer {
              return match n {
                true => 1
                _ when p == "y" => 0
              };
            }
            """));

        Assert.Equal("TRULIC2097", diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        // The message names the match subject and the guarded arm's position.
        Assert.Contains("match on 'n'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("arm 2", diag.Message, StringComparison.Ordinal);
        Assert.Contains("guard", diag.Message, StringComparison.Ordinal);
        // Located at the guarded arm itself, not the match head.
        Assert.Equal(5, diag.Location.Line);
        Assert.Equal(5, diag.Location.Column);
    }

    [Fact]
    public void GuardedFinalArm_SurfacedBySemanticAnalyzer_AsError()
    {
        var module = TrulicParser.Parse("""
            module Test.Guarded
            pure Pick(n: Boolean, p: String): Integer {
              return match n {
                true => 1
                _ when p == "y" => 0
              };
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var diag = Assert.Single(
            result.Diagnostics, d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    // -----------------------------------------------------------------------
    // Every pattern kind in the final position
    // -----------------------------------------------------------------------

    [Theory]
    // wildcard
    [InlineData("_ when p == \"y\" => Shape.Circle")]
    // bare variant
    [InlineData("Square when p == \"y\" => Shape.Circle")]
    // positional destructuring
    [InlineData("Square(w) when p == \"y\" => Shape.Circle")]
    // named-record destructuring
    [InlineData("Square { Width: w } when p == \"y\" => Shape.Circle")]
    public void GuardedFinalArm_EveryPatternKind_ProducesTRULIC2097(string finalArm)
    {
        var diags = Analyze($$"""
            module Test.Guarded
            union Shape {
              Circle
              Square(Width: Integer)
            }
            pure Flip(s: Shape, p: String): Shape {
              return match s {
                Circle => Shape.Square(1)
                {{finalArm}}
              };
            }
            """);

        var errors = diags.Where(d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch).ToList();
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("arm 2", error.Message, StringComparison.Ordinal);

        // TRULIC2077 keeps its own job: naming the uncovered variant. `Circle` is
        // covered by the unguarded first arm, so exactly one variant (`Square`)
        // is reported — the variant code must not be swallowed by the guarded-arm error,
        // nor duplicated by it.
        var variantWarning = Assert.Single(
            diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.Contains("Square", variantWarning.Message, StringComparison.Ordinal);
        Assert.Equal(DiagnosticSeverity.Error, variantWarning.Severity);
    }

    /// <summary>
    /// #605: TRULIC2097 leaves a guarded match to the guard-cover proof of
    /// <c>trulic compile</c> where the proof answers it, so a guard cover the
    /// proof shows total is not refused. <c>GuardCoverAgreementTests</c> holds
    /// the proof to answering every match left to it.
    /// </summary>
    [Theory]
    [InlineData("", "n: Integer", "_ when n >= 0 => 1\n    _ when n < 0 => 0")]
    [InlineData("type Count: Integer", "n: Count", "_ when n > 0 => 1\n    _ when n <= 0 => 0")]
    [InlineData("", "n: Decimal", "_ when n >= 0.0 => 1\n    _ when n < 0.0 => 0")]
    [InlineData("", "n: Integer", "1 => 1\n    _ when n > 5 => 9")]
    // a guard that reads another name of number or Boolean type
    [InlineData("", "n: Integer, p: Boolean", "1 => 1\n    _ when p => 9")]
    // an alias, which the code-gen rewriter unwraps to `.Value`
    [InlineData("type Small: Integer\n  check value >= 1 && value <= 3 rejects RE.Bad\n", "n: Small", "1 => 1\n    _ when n > 2 => 9")]
    public void GuardedMatch_TheProofAnswers_IsLeftToIt(string declarations, string parameters, string arms)
    {
        Assert.Empty(Analyze($$"""
            module Test.Guarded
            error RE { Bad }
            {{declarations}}
            pure Pick({{parameters}}): Integer {
              return match n {
                {{arms}}
              };
            }
            """));
    }

    /// <summary>
    /// Where the guard-cover proof declines, TRULIC2097 keeps the match, so no
    /// non-total match goes unanswered by both tiers.
    /// </summary>
    [Theory]
    // a guard that reads a name the proof cannot state
    [InlineData("", "n: Integer, p: String", "", "1 => 1\n    _ when p == \"y\" => 9")]
    // a path guard
    [InlineData("", "n: Integer", "if (n > 5) { return match n { _ when n > 7 => 1 }; }", "_ when n > 9 => 9")]
    // a `let`-bound subject
    [InlineData("", "k: Integer", "let n = k;", "_ when n > 9 => 9")]
    // another mention of the subject in the root
    [InlineData("", "n: Integer", "let m = n + 1;", "_ when n > 9 => 9")]
    // another mention of a name the guard reads
    [InlineData("", "n: Integer, p: Boolean", "let q = !p;", "1 => 1\n    _ when p => 9")]
    // an alias subject whose `check` the proof cannot state
    [InlineData("type Half: Integer\n  check value / 2 >= 0 rejects RE.Bad\n", "n: Half", "", "1 => 1\n    _ when n > 2 => 9")]
    // a guard name whose alias `check` the proof cannot state
    [InlineData("type Half: Integer\n  check value / 2 >= 0 rejects RE.Bad\n", "n: Integer, h: Half", "", "1 => 1\n    _ when h > 2 => 9")]
    // a `let`-bound name the guard reads
    [InlineData("", "n: Integer", "let p = n > 3;", "1 => 1\n    _ when p => 9")]
    public void GuardedMatch_TheProofDeclines_KeepsTRULIC2097(
        string declarations, string parameters, string prelude, string arms)
    {
        Assert.NotEmpty(GuardedArmErrors($$"""
            module Test.Guarded
            error RE { Bad }
            {{declarations}}
            pure Pick({{parameters}}): Integer {
              {{prelude}}
              return match n {
                {{arms}}
              };
            }
            """));
    }

    /// <summary>
    /// A path condition over names the match does not read narrows nothing
    /// the guard-cover proof reads, so the proof answers the match under it
    /// (#751). An early exit and an explicit <c>else</c> are one condition,
    /// so the two spellings build alike. The full analysis runs, so "builds"
    /// means no error at all.
    /// </summary>
    [Theory]
    [InlineData("if (stop) { return 2; }\n  return match n {\n    _ when n > 0 => 1\n    _ when n <= 0 => 0\n  };")]
    [InlineData("if (stop) { return 2; } else {\n    return match n {\n      _ when n > 0 => 1\n      _ when n <= 0 => 0\n    };\n  }")]
    public void AGuardedMatch_UnderAConditionOverAnotherName_IsLeftToTheProof(string body)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Guarded

            pure Sign(n: Integer, stop: Boolean): Integer
              verify "rows" {
                (1, false) == 1
                (-1, false) == 0
                (0, true) == 2
              }
            {
              {{body}}
            }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(d => $"{d.Code}: {d.Message}")));
    }

    /// <summary>
    /// The control: a path condition that reads the subject may narrow it,
    /// so the proof declines and TRULIC2097 keeps the match, in either
    /// spelling.
    /// </summary>
    [Theory]
    [InlineData("if (n > 5) { return 2; }\n  return match n {\n    _ when n > 0 => 1\n    _ when n <= 0 => 0\n  };")]
    [InlineData("if (n > 5) { return 2; } else {\n    return match n {\n      _ when n > 0 => 1\n      _ when n <= 0 => 0\n    };\n  }")]
    public void AGuardedMatch_UnderAConditionOnItsSubject_KeepsTRULIC2097(string body)
    {
        Assert.NotEmpty(GuardedArmErrors($$"""
            module Test.Guarded

            pure Sign(n: Integer): Integer {
              {{body}}
            }
            """));
    }

    [Fact]
    public void GuardedMatch_UnderAnEntryCheck_KeepsTRULIC2097()
    {
        // The function body runs only under `n > 0`, an entry precondition the
        // guard-cover proof declines.
        Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            error KE { Bad }
            pure Keep(n: Integer): Boolean
              check n > 0 rejects KE.Bad
            {
              return match n {
                _ when n > 7 => true
              };
            }
            """));
    }

    [Fact]
    public void GuardedFinalArm_LiteralPattern_ProducesTRULIC2097()
    {
        var diag = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            pure Name(n: Integer, p: String): String {
              return match n {
                1 => "one"
                2 when p == "y" => "two"
              };
            }
            """));
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("match on 'n'", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GuardedFinalArm_AfterANegativeLiteralPattern_ProducesTRULIC2097()
    {
        var diag = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            pure Name(n: Integer, p: String): String {
              return match n {
                -1 => "negative one"
                _ when p == "y" => "other"
              };
            }
            """));

        Assert.Equal(DiagnosticCodes.GuardedArmCannotCloseMatch, diag.Code);
    }

    [Fact]
    public void GuardedArm_StatementPositionMatch_ProducesTRULIC2097()
    {
        // Statement-shaped `match` lowers to a C# switch *statement*. It does
        // NOT quietly fall out of the block: EmitMatchStatement synthesises a
        // `default:` label throwing the same
        // InvalidOperationException("Non-exhaustive match") the expression form
        // appends as a trailing arm. Same defect, same host exception, so it is
        // diagnosed identically.
        var diag = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            pure Route(a: Boolean, b: Boolean): String {
              match a {
                true => {
                  return "first";
                }
                _ when b => {
                  return "second";
                }
              };
            }
            """));
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("arm 2", diag.Message, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // All errors are reported, not just the first
    // -----------------------------------------------------------------------

    [Fact]
    public void MultipleGuardedMatches_EachReported_WithDistinctLocations()
    {
        var module = TrulicParser.Parse("""
            module Test.Guarded
            pure First(n: Boolean, p: String): Integer {
              return match n {
                true => 1
                _ when p == "y" => 0
              };
            }
            pure Second(n: Boolean, p: String): Integer {
              return match n {
                false => 1
                _ when p == "y" => 0
              };
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var errors = result.Diagnostics
            .Where(d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch)
            .OrderBy(d => d.Location.Line)
            .ToList();

        Assert.Equal(2, errors.Count);
        Assert.Equal(5, errors[0].Location.Line);
        Assert.Equal(11, errors[1].Location.Line);
        Assert.All(errors, e => Assert.Equal(DiagnosticSeverity.Error, e.Severity));
    }

    [Fact]
    public void SeveralGuardedArms_InOneMatch_ReportsEachGuardedArm()
    {
        var diags = GuardedArmErrors("""
            module Test.Guarded
            pure Route(a: Boolean, b: Boolean, c: Boolean): String {
              return match a {
                _ when b => "b"
                _ when c => "c"
              };
            }
            """);
        Assert.Equal(2, diags.Count);
        Assert.Contains(diags, d => d.Message.Contains("arm 1", StringComparison.Ordinal));
        Assert.Contains(diags, d => d.Message.Contains("arm 2", StringComparison.Ordinal));
        Assert.Equal([4, 5], diags.Select(d => d.Location.Line).OrderBy(l => l).ToArray());
    }

    [Fact]
    public void GuardedArmCannotCloseMatch_IsNonOverridable()
    {
        // Band membership is by numeric RANGE, not an explicit code list: only
        // the four deliberately-overridable band-2 codes are named in the
        // dogfooded ConfigSeverityPolicy, and everything else in band 2 falls
        // through its `(2, _) => false` row. Pinned through the policy function
        // itself because a renumber is exactly the edit that can silently move
        // a code out of its band — and totality is a soundness floor that must
        // not be silenceable via trulic.json.
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(
                2, DiagnosticCodes.GuardedArmCannotCloseMatch));

        // The band the code actually sits in, so the two cannot drift apart.
        Assert.StartsWith("TRULIC2", DiagnosticCodes.GuardedArmCannotCloseMatch, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // Code roots the per-declaration walk never reached (#587)
    // -----------------------------------------------------------------------

    [Fact]
    public void GuardedArm_InRefinedAliasCheck_ProducesTRULIC2097()
    {
        // A refined alias's `check` lowers into its `Create`, and
        // CodeRootEnumerator drives the walk there.
        var module = TrulicParser.Parse("""
            module Test.Guarded
            error AliasError { Bad }
            type Code: String
              check match value {
                "a" => true
                _ when value != "" => true
              } rejects AliasError.Bad
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var diag = Assert.Single(
            result.Diagnostics, d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("match on 'value'", diag.Message, StringComparison.Ordinal);
        Assert.Equal(6, diag.Location.Line);
    }

    [Fact]
    public void GuardedArm_InTransitionArrowCheck_ProducesTRULIC2097()
    {
        // Same gap on the other side: transition-arrow checks, target payloads
        // and with-updates were also unwalked roots.
        var module = TrulicParser.Parse("""
            module Test.Guarded
            error AliasError { Bad }
            union St { Open, Shut }
            entity Door {
              Id: String
              State: St

              transitions on State {
                Close(p: Boolean) {
                  Open => Shut
                    check match p {
                      true => true
                      _ when p => false
                    } rejects AliasError.Bad
                }
              }
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var diag = Assert.Single(
            result.Diagnostics, d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("match on 'p'", diag.Message, StringComparison.Ordinal);
        Assert.Equal(13, diag.Location.Line);
    }

    [Fact]
    public void GuardedArm_InAFactsWith_ProducesTRULIC2097()
    {
        // Re-expressed from a projection handler's `return match state` (#744, D5).
        var module = TrulicParser.Parse("""
            module Test.Guarded
            union Ev { Bump(By: Integer) }
            shape Counter {
              Total: Integer
              transitions {
                init {
                  Total: 0
                }

                Ev {
                  Bump evt: _ => with {
                    Total: match Total {
                      _ when evt.By > 0 => Total
                    }
                  }
                }
              }
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        var diag = Assert.Single(
            result.Diagnostics, d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    // -----------------------------------------------------------------------
    // Positive cases — the rule must not over-fire
    // -----------------------------------------------------------------------

    [Fact]
    public void UnguardedCatchAll_AfterGuardedArm_Passes()
    {
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            pure Pick(n: Boolean, p: String): Integer {
              return match n {
                true => 1
                _ when p == "y" => 0
                _ => 2
              };
            }
            """));
    }

    [Fact]
    public void GuardedArm_NotFinal_ClosedByLaterUnguardedArms_Passes()
    {
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            union Status { Draft, Active }
            pure Describe(s: Status, p: String): String {
              return match s {
                Draft when p == "y" => "urgent draft"
                Draft => "draft"
                Active => "active"
              };
            }
            """));
    }

    [Fact]
    public void ExhaustiveClosedUnion_NoGuards_Passes()
    {
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            union Status { Draft, Active }
            pure Describe(s: Status): String {
              return match s {
                Draft => "draft"
                Active => "active"
              };
            }
            """));
    }

    [Fact]
    public void BooleanSubject_BothLiteralsUnguarded_PlusGuardedArm_Passes()
    {
        // `true` and `false` unguarded close a Boolean subject, so the extra
        // guarded arm cannot make the match fall through.
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            pure Pick(n: Boolean, p: String): Integer {
              return match n {
                _ when p == "y" => 9
                true => 1
                false => 0
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // The Boolean pair must close the match however the subject is spelled.
    // TRULIC2097 is a hard, NON-OVERRIDABLE error, so a
    // false positive here is unsuppressable — the check must fail open on a
    // subject it cannot type, never closed.
    // -----------------------------------------------------------------------

    [Theory]
    // Control: a plain Boolean parameter; pins that the computed cases
    // below pass for the right reason.
    [InlineData("b: Boolean, p: String", "b")]
    // Computed subjects — no declared type to look up anywhere.
    [InlineData("x: Integer, p: String", "(x > 0)")]
    [InlineData("x: Integer, p: String", "(x == 0)")]
    [InlineData("a: Boolean, b: Boolean, p: String", "(a && b)")]
    [InlineData("a: Boolean, p: String", "(!a)")]
    [InlineData("x: Integer, p: String", "((x > 0))")]
    public void GuardedArm_BooleanSubjectHoweverSpelled_ClosedByBothLiterals_Passes(
        string parameters, string subject)
    {
        Assert.Empty(GuardedArmErrors($$"""
            module Test.Guarded
            pure Pick({{parameters}}): Integer {
              return match {{subject}} {
                true => 1
                false => 2
                _ when p == "y" => 3
              };
            }
            """));
    }

    [Fact]
    public void GuardedArm_BooleanReturningCallSubject_ClosedByBothLiterals_Passes()
    {
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            pure Positive(x: Integer): Boolean {
              return x > 0;
            }
            pure Pick(x: Integer, p: String): Integer {
              return match Positive(x) {
                true => 1
                false => 2
                _ when p == "y" => 3
              };
            }
            """));
    }

    [Fact]
    public void GuardedArm_LetBoundBooleanSubject_ClosedByBothLiterals_Passes()
    {
        // A `let` binding is not in the subject scope this check sees, so the
        // subject types as unknown — which must not manufacture a hard error.
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            pure Pick(x: Integer, p: String): Integer {
              let b = x > 0;
              return match b {
                true => 1
                false => 2
                _ when p == "y" => 3
              };
            }
            """));
    }

    [Fact]
    public void GuardedArm_AliasOfBooleanSubject_ClosedByBothLiterals_Passes()
    {
        // The subject types as `Flag`, not `Boolean`. Resolving the alias chain
        // to its base is what makes the pair count.
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            type Flag: Boolean
            pure Pick(f: Flag, p: String): Integer {
              return match f {
                true => 1
                false => 2
                _ when p == "y" => 3
              };
            }
            """));
    }

    [Fact]
    public void GuardedArm_BooleanShapeFieldSubject_ClosedByBothLiterals_Passes()
    {
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            shape S {
              Flag: Boolean
            }
            pure Pick(s: S, p: String): Integer {
              return match s.Flag {
                true => 1
                false => 2
                _ when p == "y" => 3
              };
            }
            """));
    }

    [Fact]
    public void GuardedArm_ComputedSubject_IsDiagnosed_WhenGenuinelyNonTotal()
    {
        // #603 repro 2. This match really is
        // non-total — `x > 0` false with `p` not "y" reaches no arm and throws at
        // run time. The subject is positively typed: a comparison yields
        // Boolean whatever its operands are, so `true` alone does not close it.
        var diag = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            pure Pick(x: Integer, p: String): Integer {
              return match (x > 0) {
                true => 1
                _ when p == "y" => 3
              };
            }
            """));

        Assert.Equal("TRULIC2097", diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        // The message names the computed subject in canonical form.
        Assert.Contains("match on 'x > 0'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("arm 2", diag.Message, StringComparison.Ordinal);
        Assert.Equal(5, diag.Location.Line);
        Assert.Equal(5, diag.Location.Column);
    }

    [Theory]
    // Every operator family that yields Boolean, each with only one of the pair
    // covered so the match is genuinely non-total.
    [InlineData("x: Integer, p: String", "(x > 0)")]
    [InlineData("x: Integer, p: String", "(x >= 0)")]
    [InlineData("x: Integer, p: String", "(x < 0)")]
    [InlineData("x: Integer, p: String", "(x <= 0)")]
    [InlineData("x: Integer, p: String", "(x == 0)")]
    [InlineData("x: Integer, p: String", "(x != 0)")]
    [InlineData("a: Boolean, b: Boolean, p: String", "(a && b)")]
    [InlineData("a: Boolean, b: Boolean, p: String", "(a || b)")]
    [InlineData("a: Boolean, p: String", "(!a)")]
    // A comparison over STRINGS is Boolean too — the result type does not
    // depend on the operand type.
    [InlineData("s: String, p: String", "(s == \"a\")")]
    public void GuardedArm_EveryBooleanYieldingOperator_IsDiagnosed_WhenNonTotal(
        string parameters, string subject)
    {
        var diag = Assert.Single(GuardedArmErrors($$"""
            module Test.Guarded
            pure Pick({{parameters}}): Integer {
              return match {{subject}} {
                true => 1
                _ when p == "y" => 3
              };
            }
            """));
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    [Theory]
    [InlineData("n: Integer, p: String", "n")]
    [InlineData("s: String, p: String", "s")]
    public void GuardedArm_PositivelyNonBooleanSubject_BooleanLiteralArms_StillProducesTRULIC2097(
        string parameters, string subject)
    {
        // A subject whose declared type is KNOWN and is not Boolean-based does
        // not get the pair credited: `true`/`false` arms against an Integer are
        // a typing defect, not a total match, and blessing them here would let
        // TRULIC2097 certify a match that genuinely has no arm to run.
        Assert.NotEmpty(GuardedArmErrors($$"""
            module Test.Guarded
            pure Pick({{parameters}}): Integer {
              return match {{subject}} {
                true => 1
                false => 2
                _ when p == "y" => 3
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // The union closer must fail open too.
    // `subjectVariants` is null both for "not a union" and for "could not pin
    // WHICH union" — two unions sharing variant names is ordinary domain
    // modelling and trips the #470 ambiguity guard. Treating the second as the
    // first manufactures a hard error from ignorance.
    // -----------------------------------------------------------------------

    /// <summary>Two unions that share variant names, so no strategy can pin one.</summary>
    private const string AmbiguousUnions = """
        union DocStatus {
          Draft
          Active
        }
        union OrderStatus {
          Draft
          Active
          Cancelled
        }
        pure StatusOf(n: Integer): DocStatus {
          if (n > 0) {
            return DocStatus.Active;
          }
          return DocStatus.Draft;
        }
        """;

    [Fact]
    public void GuardedArm_CallSubject_AllVariantsUnguarded_Passes()
    {
        // `Draft` and `Active` are both covered by unguarded arms, so the match
        // is total — the guarded arm is an extra, more specific case.
        Assert.Empty(GuardedArmErrors($$"""
            module Test.Guarded
            {{AmbiguousUnions}}
            pure Describe(n: Integer, urgent: Boolean): String {
              return match StatusOf(n) {
                Draft when urgent => "urgent draft"
                Draft => "draft"
                Active => "active"
              };
            }
            """));
    }

    [Fact]
    public void GuardedArm_LetBoundUnionSubject_AllVariantsUnguarded_Passes()
    {
        Assert.Empty(GuardedArmErrors($$"""
            module Test.Guarded
            {{AmbiguousUnions}}
            pure Describe(n: Integer, urgent: Boolean): String {
              let s = StatusOf(n);
              return match s {
                Draft when urgent => "urgent draft"
                Draft => "draft"
                Active => "active"
              };
            }
            """));
    }

    /// <summary>
    /// An ALIAS over a union renames it, so the union's effective variants are
    /// the alias subject's domain. Every spelling of the subject lowers (#620),
    /// so a decline here is a live hole: the alias twin of a guarded-and-open
    /// match compiles clean and throws at run time where its direct twin is
    /// refused.
    /// Both directions are asserted, so a resolution that fires on everything
    /// fails just as loudly as one that fires on nothing.
    /// </summary>
    // -----------------------------------------------------------------------
    // The alias walk continues in the ALIAS DECLARATION's scope. Resolving
    // downstream hops in the CONSUMER's table means a base union the consumer
    // never imported ends the walk, the subject does not pin, and TRULIC2097
    // is skipped — on a match the emitter lowers to a real switch that falls
    // through and throws.
    // -----------------------------------------------------------------------

    private const string AliasLib = """
        module A.Lib
        union Status {
          Draft
          Active(Level: Integer)
        }
        type SA: Status
        """;

    private static List<Diagnostic> GuardedArmErrorsTwoModules(string consumer, string other)
    {
        var consumerModule = TrulicParser.Parse(consumer);
        var otherModule = TrulicParser.Parse(other);
        return SemanticAnalyzer.Analyze([consumerModule, otherModule]).Diagnostics
            .Where(d => string.Equals(
                d.Code, DiagnosticCodes.GuardedArmCannotCloseMatch, StringComparison.Ordinal))
            .ToList();
    }

    [Theory]
    // The base union hidden by a selective import — the finding.
    [InlineData("import A.Lib { SA }")]
    // The silence twins for the OTHER direction: the same match must be refused
    // however the alias's base happens to be imported, so the import filter is
    // shown to be the variable rather than the match's shape.
    [InlineData("import A.Lib { SA, Status }")]
    [InlineData("import A.Lib")]
    public void GuardedArm_AliasSubject_IsRefused_WhateverTheImportFilterHides(string importLine)
    {
        var diag = Assert.Single(GuardedArmErrorsTwoModules($$"""
            module Z.Consumer
            {{importLine}}
            pure Weigh(s: SA, n: String): Integer {
              return match s {
                Draft when n == "y" => 0
                Active(k) => k
              };
            }
            """, AliasLib));
        Assert.Equal(DiagnosticCodes.GuardedArmCannotCloseMatch, diag.Code);
    }

    private const string WideLib = """
        module Alpha.Wide
        type Base: Integer
        type Public: Base
        """;

    /// <summary>
    /// #605: the proof reads an alias chain hop by hop by bare name. A local
    /// <c>Base</c> beside an imported <c>type Public: Base</c> would make it
    /// read <c>Public</c> as a <c>Decimal</c>, so TRULIC2097 keeps the match;
    /// without the local name the chain reads as declared and the match is
    /// left to the proof.
    /// </summary>
    [Theory]
    [InlineData("type Base: Decimal", true)]
    [InlineData("", false)]
    public void GuardedMatch_OverAnImportedAlias_IsLeftToTheProof_OnlyWhereItsChainReadsAsDeclared(
        string local, bool kept)
    {
        var errors = GuardedArmErrorsTwoModules($$"""
            module Beta.Narrow
            import Alpha.Wide { Public }
            {{local}}
            pure F(n: Public): Integer {
              return match n {
                _ when n < 3000000000 => 1
              };
            }
            """, WideLib);
        Assert.Equal(kept, errors.Count > 0);
    }

    private const string QualifiedLib = """
        module Alpha.Lib
        union Ev {
          Payload(Value: Integer)
          Empty
        }
        type EvAlias: Ev
        """;

    /// <summary>
    /// #605: a variant arm qualified by the module, the import's alias or an
    /// alias of the union names the subject's union declaration, so the match
    /// is left to the guard-cover proof as the bare arm is. A same-named local
    /// union's spelling does not name it, so TRULIC2097 keeps that match.
    /// </summary>
    [Theory]
    [InlineData("import Alpha.Lib as L { Ev }", "Ev", "L.Ev.Payload", "L.Ev.Empty", "", false)]
    [InlineData("import Alpha.Lib", "Ev", "Alpha.Lib.Ev.Payload", "Alpha.Lib.Ev.Empty", "", false)]
    [InlineData("import Alpha.Lib", "EvAlias", "EvAlias.Payload", "EvAlias.Empty", "", false)]
    [InlineData("import Alpha.Lib { EvAlias }", "EvAlias", "Ev.Payload", "Alpha.Lib.Ev.Empty",
        "union Ev {\n  Payload(Value: Integer)\n  Empty\n}", true)]
    public void GuardedArm_QualifiedVariant_IsLeftToTheProof_WhereItNamesTheSubjectsUnion(
        string importLine, string subjectType, string payload, string empty, string local, bool kept)
    {
        var errors = GuardedArmErrorsTwoModules($$"""
            module Beta.App
            {{importLine}}
            {{local}}
            pure F(e: {{subjectType}}): Integer {
              return match e {
                {{payload}}(v) when v > 0 => 1
                {{payload}}(v) when v <= 0 => 2
                {{empty}} => 0
              };
            }
            """, QualifiedLib);
        Assert.Equal(kept, errors.Count > 0);
    }

    [Fact]
    public void GuardedArm_AliasSubject_HiddenBase_TotalCover_StaysSilent()
    {
        // The must-not-over-fire twin: reaching the union through the hidden
        // base must not make a TOTAL match diagnose.
        Assert.Empty(GuardedArmErrorsTwoModules("""
            module Z.Consumer
            import A.Lib { SA }
            pure Weigh(s: SA, n: Integer): Integer {
              return match s {
                Draft when n > 0 => 0
                Draft => 5
                Active(k) => k
              };
            }
            """, AliasLib));
    }

    [Fact]
    public void GuardedArm_AliasOfUnionSubject_TotalCover_StaysSilent()
    {
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            union DocStatus {
              Draft
              Active
            }
            type Doc: DocStatus
            pure Describe(d: Doc, urgent: Boolean): String {
              return match d {
                Draft when urgent => "urgent draft"
                Draft => "draft"
                Active => "active"
              };
            }
            """));
    }

    [Fact]
    public void GuardedArm_AliasOfUnionSubject_VariantReachableOnlyThroughAGuard_Fires()
    {
        // `Active` is reachable only through the guard, so the match closes on
        // nothing — the same verdict its direct-union twin already got.
        var diag = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            union DocStatus {
              Draft
              Active
            }
            type Doc: DocStatus
            pure Describe(d: Doc, urgent: String): String {
              return match d {
                Draft => "draft"
                Active when urgent == "y" => "urgent"
              };
            }
            """));
        Assert.Equal(DiagnosticCodes.GuardedArmCannotCloseMatch, diag.Code);
        Assert.Contains("'d'", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GuardedArm_AliasOfErrorUnionSubject_UsesTheEFFECTIVEVariants_AndFires()
    {
        // The shape that made the raw-variant reading unsafe, now answered
        // correctly rather than declined. `RejE` is an extern's error, so
        // `Unexpected` is injected into its EFFECTIVE variants while the raw
        // declaration lists only `Bad`. Routing through the
        // variant-domain owner sees the injected variant, finds it uncovered,
        // and fires — where a raw read would have called the match closed.
        var diag = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            error RejE {
              Bad
            }
            type AliasE: RejE
            extern Fetch(key: String): Result<String, RejE>
            pure Describe(e: AliasE, p: String): String {
              return match e {
                Bad => "bad"
                _ when p == "y" => "u"
              };
            }
            """));
        Assert.Equal(DiagnosticCodes.GuardedArmCannotCloseMatch, diag.Code);
    }

    [Fact]
    public void GuardedArm_AliasOfErrorUnionSubject_CoveringTheInjectedVariant_StaysSilent()
    {
        // The silence twin of the fire above, and the proof that the effective
        // set is what is consulted: adding an unguarded `Unexpected` arm — a
        // variant the DECLARATION does not list — closes the match.
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            error RejE {
              Bad
            }
            type AliasE: RejE
            extern Fetch(key: String): Result<String, RejE>
            pure Describe(e: AliasE, p: String): String {
              return match e {
                Bad => "bad"
                Unexpected(x, t, d) => "unexpected"
                _ when p == "y" => "u"
              };
            }
            """));
    }

    [Fact]
    public void GuardedArm_DirectErrorUnionSubject_UsesEffectiveVariants_AndFires()
    {
        // The companion direction, and the reason the effective-variant path
        // exists: spelled directly, the injected `Unexpected` is uncovered, so
        // the match is not total and TRULIC2097 fires. Declining the alias case
        // must not weaken this one.
        var diag = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            error RejE {
              Bad
            }
            extern Fetch(key: String): Result<String, RejE>
            pure Describe(e: RejE, p: String): String {
              return match e {
                Bad => "bad"
                _ when p == "y" => "u"
              };
            }
            """));
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    [Fact]
    public void GuardedArm_AliasOfBooleanSubject_IsStillChecked()
    {
        // Only the UNION source is dropped from the alias path. Resolving an
        // alias to `Boolean` stays, because dropping it would reintroduce the
        // round-1 false positive: `true` + `false` close this match, and firing
        // here would be unsuppressable.
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            type Flag: Boolean
            pure Pick(f: Flag, p: String): Integer {
              return match f {
                true => 1
                false => 2
                _ when p == "y" => 3
              };
            }
            """));

        // ...and it is a real check, not a blanket skip: without the `false` arm
        // the pair never forms and the guard is all that is left.
        Assert.NotEmpty(GuardedArmErrors("""
            module Test.Guarded
            type Flag: Boolean
            pure Pick(f: Flag, p: String): Integer {
              return match f {
                true => 1
                _ when p == "y" => 3
              };
            }
            """));
    }

    [Fact]
    public void GuardedArm_ResolvableUnionSubject_MissingVariant_StillProducesTRULIC2097()
    {
        // The rule must keep firing wherever the union IS pinned — failing open
        // is for ignorance, not a general amnesty.
        var diag = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            union Status {
              Draft
              Active
            }
            pure Describe(s: Status, urgent: String): String {
              return match s {
                Draft => "draft"
                Active when urgent == "y" => "urgent"
              };
            }
            """));
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    // -----------------------------------------------------------------------
    // The predicates the totality owner is advertised to reuse
    // -----------------------------------------------------------------------

    [Fact]
    public void PartialDestructuring_DoesNotCoverItsVariant()
    {
        // ClosedByUnguardedArms reuses MatchArmSubsumption.IsTotalVariantPattern
        // rather than a second notion of "covers". A partial destructuring
        // constrains a field value, so it matches only a subset of the variant
        // and cannot close the match — dropping that reuse would silently accept
        // this.
        var diag = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            union Shape {
              Circle
              Square(Width: Integer)
            }
            pure Flip(s: Shape, p: String): Integer {
              return match s {
                Circle => 0
                Square { Width: 1 } => 1
                _ when p == "y" => 2
              };
            }
            """));
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    [Fact]
    public void TotalDestructuring_DoesCoverItsVariant()
    {
        // The companion direction: a destructuring whose every field binds is
        // total, so the same match IS closed and must stay silent.
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            union Shape {
              Circle
              Square(Width: Integer)
            }
            pure Flip(s: Shape, p: String): Integer {
              return match s {
                Circle => 0
                Square { Width: w } => w
                _ when p == "y" => 2
              };
            }
            """));
    }

    /// <summary>
    /// The broadest part of the rule: any subject whose declared type
    /// resolves to something
    /// other than a union or Boolean is an OPEN domain, closed only by an
    /// unguarded `_`. Literal arms cannot cover it however many there are.
    /// </summary>
    [Theory]
    [InlineData("n: Integer, p: String", "n", "1 => 1\n    2 => 2")]
    [InlineData("s: String, p: String", "s", "\"a\" => 1\n    \"b\" => 2")]
    [InlineData("d: Decimal, p: String", "d", "1.00 => 1\n    2.00 => 2")]
    public void OpenDomainSubject_IsChecked_AndOnlyAWildcardCloses(
        string parameters, string subject, string arms)
    {
        Assert.NotEmpty(GuardedArmErrors($$"""
            module Test.Guarded
            pure Pick({{parameters}}): Integer {
              return match {{subject}} {
                {{arms}}
                _ when p == "y" => 9
              };
            }
            """));

        // The same match with an unguarded catch-all is closed.
        Assert.Empty(GuardedArmErrors($$"""
            module Test.Guarded
            pure Pick({{parameters}}): Integer {
              return match {{subject}} {
                {{arms}}
                _ when p == "y" => 9
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void ShapeFieldSubject_OfOpenDomainType_IsChecked()
    {
        Assert.NotEmpty(GuardedArmErrors("""
            module Test.Guarded
            shape Order {
              Total: Integer
            }
            pure Pick(o: Order, p: String): Integer {
              return match o.Total {
                1 => 1
                _ when p == "y" => 9
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Why the union cannot be inferred from the arm names
    // -----------------------------------------------------------------------

    /// <summary>
    /// The twin fixtures: two modules identical but for ONE type name. Whichever
    /// union `StatusOf` returns, the match presents the same arm names over the
    /// same pair of visible unions — yet the `Sm` version is total and the `Bg`
    /// version is not (`Cancelled` is reachable only through the guard).
    /// </summary>
    private static string Twin(string returns) => $$"""
        module Test.Guarded
        union Sm {
          Draft
          Active
        }
        union Bg {
          Draft
          Active
          Cancelled
        }
        pure StatusOf(n: Integer): {{returns}} {
          return {{returns}}.Draft;
        }
        pure Describe(n: Integer, urgent: Boolean): String {
          return match StatusOf(n) {
            Draft => "d"
            Active => "a"
            _ when urgent => "u"
          };
        }
        """;

    /// <summary>
    /// THE ACID TEST, and the regression guard against anyone reintroducing
    /// inference over candidate unions. The twins are separated by READING
    /// <c>StatusOf</c>'s declared return type — the only thing that
    /// distinguishes them — so <c>Sm</c> stays silent and <c>Bg</c> fires. No
    /// rule that infers a union from the arm names can produce this pair: one
    /// over any candidate certifies <c>Bg</c> as total, and one tightened to
    /// maximal candidates breaks <c>Sm</c>.
    /// </summary>
    [Fact]
    public void TwinFixtures_AreSeparatedByTheDeclaredReturnType_NotByInference()
    {
        // Sm: `Draft` and `Active` are the whole union, both covered unguarded —
        // the match IS total and firing here would be an unsuppressable false
        // positive.
        Assert.Empty(GuardedArmErrors(Twin("Sm")));

        // Bg: `Cancelled` is reachable only through the guard — the match is NOT
        // total, and it throws at run time when `urgent` is false.
        var diag = Assert.Single(GuardedArmErrors(Twin("Bg")));
        Assert.Equal("TRULIC2097", diag.Code);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("match on 'StatusOf(n)'", diag.Message, StringComparison.Ordinal);
        Assert.Contains("arm 3", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TwinFixtures_VerdictSurvivesABystanderUnion()
    {
        // The property the superseded inference rule violated: a union the match
        // never mentions must not change either twin's verdict. Both twins
        // already declare the other's union as a bystander (see `Twin`); adding a
        // THIRD, differently-shaped one must not move either.
        const string bystander = """
            union Unrelated {
              Draft
              Active
              Archived
            }
            """;
        string WithBystander(string returns) =>
            Twin(returns).Replace("union Sm {", bystander + "union Sm {", StringComparison.Ordinal);

        Assert.Empty(GuardedArmErrors(WithBystander("Sm")));
        Assert.Equal(
            Assert.Single(GuardedArmErrors(Twin("Bg"))).Message,
            Assert.Single(GuardedArmErrors(WithBystander("Bg"))).Message);
    }

    [Fact]
    public void LetBoundSubject_IsDiagnosed_WithOrWithoutABystanderUnion()
    {
        // #603 repro 3: the subject IS a binding of a typed parameter, so the
        // type is one hop away — `BoundSites` threads it and the check inherits
        // it. `Cancelled` is uncovered, so the match is genuinely non-total.
        const string withoutBystander = """
            module Test.Guarded
            union Status {
              Draft
              Active
              Cancelled
            }
            pure Describe(s: Status, urgent: Boolean): String {
              let t = s;
              return match t {
                Draft => "d"
                Active when urgent => "a"
              };
            }
            """;
        const string withBystander = """
            module Test.Guarded
            union Status {
              Draft
              Active
              Cancelled
            }
            union Small3 {
              Draft
              Active
            }
            pure Describe(s: Status, urgent: Boolean): String {
              let t = s;
              return match t {
                Draft => "d"
                Active when urgent => "a"
              };
            }
            """;
        var without = Assert.Single(GuardedArmErrors(withoutBystander));
        var with = Assert.Single(GuardedArmErrors(withBystander));
        Assert.Equal("TRULIC2097", without.Code);
        Assert.Contains("match on 't'", without.Message, StringComparison.Ordinal);
        // The bystander is a superset of the arm names, so an inferential rule
        // would have silenced the second module. The verdict is identical.
        Assert.Equal(without.Message, with.Message);
    }

    // -----------------------------------------------------------------------
    // Subject kinds the binder types (#603) — the construct axis
    // -----------------------------------------------------------------------

    /// <summary>
    /// One shape, six spellings of the same non-total match. Each subject kind
    /// must be diagnosed, so a regression in any one branch of the resolver
    /// fails here rather than silently narrowing the rule back.
    /// </summary>
    [Theory]
    // parameter — the case that always worked
    [InlineData("s: Status, p: String", "s", "")]
    // shape field
    [InlineData("h: Holder, p: String", "h.S", "")]
    // call result
    [InlineData("n: Integer, p: String", "StatusOf(n)", "")]
    // let bound from a parameter
    [InlineData("s: Status, p: String", "t", "let t = s;")]
    // let bound from a call
    [InlineData("n: Integer, p: String", "t", "let t = StatusOf(n);")]
    // let bound from a let (two hops)
    [InlineData("s: Status, p: String", "u", "let t = s; let u = t;")]
    // annotated let over an otherwise untypeable initializer
    [InlineData("s: Status, p: String", "t", "let t: Status = s;")]
    public void SubjectKindMatrix_EverySpellingOfTheSameHole_IsDiagnosed(
        string parameters, string subject, string prelude)
    {
        var diag = Assert.Single(GuardedArmErrors($$"""
            module Test.Guarded
            union Status {
              Draft
              Active
              Cancelled
            }
            shape Holder {
              S: Status
            }
            pure StatusOf(n: Integer): Status {
              return Status.Draft;
            }
            pure Describe({{parameters}}): String {
              {{prelude}}
              return match {{subject}} {
                Draft => "d"
                Active when p == "y" => "a"
              };
            }
            """));
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    /// <summary>
    /// The silence half of the same matrix: the identical subject kinds over a
    /// match that IS total must stay quiet. A widened diagnostic gets no
    /// evidence from a corpus written before the rule existed, so the over-fire
    /// cases are written explicitly.
    /// </summary>
    [Theory]
    [InlineData("s: Status, p: String", "s", "")]
    [InlineData("h: Holder, p: String", "h.S", "")]
    [InlineData("n: Integer, p: String", "StatusOf(n)", "")]
    [InlineData("s: Status, p: String", "t", "let t = s;")]
    [InlineData("n: Integer, p: String", "t", "let t = StatusOf(n);")]
    [InlineData("s: Status, p: String", "u", "let t = s; let u = t;")]
    [InlineData("s: Status, p: String", "t", "let t: Status = s;")]
    public void SubjectKindMatrix_EverySpellingOfATotalMatch_StaysSilent(
        string parameters, string subject, string prelude)
    {
        Assert.Empty(GuardedArmErrors($$"""
            module Test.Guarded
            union Status {
              Draft
              Active
              Cancelled
            }
            shape Holder {
              S: Status
            }
            pure StatusOf(n: Integer): Status {
              return Status.Draft;
            }
            pure Describe({{parameters}}): String {
              {{prelude}}
              return match {{subject}} {
                Draft when p == "y" => "urgent draft"
                Draft => "d"
                Active => "a"
                Cancelled => "c"
              };
            }
            """));
    }

    // -----------------------------------------------------------------------
    // Subjects the resolver still declines — the residual gap, held open on
    // purpose. Each must stay SILENT even though the match is non-total:
    // over-firing a non-overridable error is worse than under-firing.
    // -----------------------------------------------------------------------

    [Fact]
    public void UnknownCallee_StaysSilent()
    {
        // No declaration to read a return type from.
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            union Status {
              Draft
              Active
              Cancelled
            }
            pure Describe(n: Integer, p: String): String {
              return match Nowhere(n) {
                Draft => "d"
                Active when p == "y" => "a"
              };
            }
            """));
    }

    [Fact]
    public void GenericReturningCallee_ReportsTheGuardedHoleAndAcceptsATotalTwin()
    {
        var error = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            pure Maybe(n: Integer): Option<Integer> {
              return Some(n);
            }
            pure Describe(n: Integer, p: String): String {
              return match Maybe(n) {
                Some(v) => "s"
                None when p == "y" => "n"
              };
            }
            """));
        Assert.Equal(DiagnosticCodes.GuardedArmCannotCloseMatch, error.Code);
        Assert.Contains("Maybe(n)", error.Message, StringComparison.Ordinal);
        Assert.Equal(new SourceLocation(8, 5), error.Location);

        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            pure Maybe(n: Integer): Option<Integer> {
              return Some(n);
            }
            pure Describe(n: Integer, p: String): String {
              return match Maybe(n) {
                Some(v) => "s"
                None => "n"
              };
            }
            """));
    }

    [Fact]
    public void UntypeableLetInitializer_DropsTheBinding_AndStaysSilent()
    {
        // A `let` whose initializer does not type leaves the name UNBOUND — it
        // must never inherit an outer same-named binding's type. Here `t` would
        // otherwise pick up the parameter `t: Status` it shadows.
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            union Status {
              Draft
              Active
              Cancelled
            }
            pure Describe(t: Status, n: Integer, p: String): String {
              let t = Nowhere(n);
              return match t {
                Draft => "d"
                Active when p == "y" => "a"
              };
            }
            """));
    }

    [Fact]
    public void ShadowingLet_UsesTheInnerBinding_NotTheOuterParameter()
    {
        // The companion direction, and the one a flat root scope gets wrong: the
        // subject `t` is the LET, whose type is `Small` (total here), not the
        // shadowed parameter's `Status` (which would be non-total and fire).
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            union Status {
              Draft
              Active
              Cancelled
            }
            union Small {
              Draft
              Active
            }
            pure SmallOf(n: Integer): Small {
              return Small.Draft;
            }
            pure Describe(t: Status, n: Integer, p: String): String {
              let t = SmallOf(n);
              return match t {
                Draft when p == "y" => "urgent"
                Draft => "d"
                Active => "a"
              };
            }
            """));

        // ...and it is a real check on the inner binding, not a blanket skip:
        // drop `Active`'s unguarded arm and the same `let` subject fires.
        Assert.NotEmpty(GuardedArmErrors("""
            module Test.Guarded
            union Status {
              Draft
              Active
              Cancelled
            }
            union Small {
              Draft
              Active
            }
            pure SmallOf(n: Integer): Small {
              return Small.Draft;
            }
            pure Describe(t: Status, n: Integer, p: String): String {
              let t = SmallOf(n);
              return match t {
                Draft => "d"
                Active when p == "y" => "a"
              };
            }
            """));
    }

    [Fact]
    public void MatchInALambdaBody_IsJudgedAsOneLevelOut()
    {
        // The #610 repro. Each rule judges a match in a lambda body as it judges
        // the same match one level out, over the lambda's own scope. Here the
        // guard-cover proof answers both, so TRULIC2097 leaves them to it.
        static List<string> Codes(string source) =>
            [.. Analyze(source).Select(d => d.Code)];

        var inLambda = Codes("""
            module Repro
            pure Keep(ns: List<Integer>, n: Integer): List<Integer> {
              return ns.filter(x => match n {
                _ when n > 0 => true
                _ when n < 0 => false
              });
            }
            """);
        var outside = Codes("""
            module Repro
            pure Keep(flag: Boolean, n: Integer): Boolean {
              return flag && match n {
                _ when n > 0 => true
                _ when n < 0 => false
              };
            }
            """);

        Assert.Empty(outside);
        Assert.Equal(outside, inLambda);
    }

    [Fact]
    public void MatchInALambdaBody_AnUncoveredVariant_IsTRULIC2077()
    {
        // No arm covers `Blue`, which throws at run time (#610).
        var diagnostic = Assert.Single(Analyze("""
            module Probe.LambdaUnion
            union Color {
              Red
              Green
              Blue
            }
            pure Keep(ns: List<Integer>, c: Color): List<Integer> {
              return ns.filter(x => match c {
                Color.Red => true
                Color.Green => false
              });
            }
            """));

        Assert.Equal(DiagnosticCodes.NonExhaustiveVariantMatch, diagnostic.Code);
        Assert.Equal("Match on 'Color' does not cover variant 'Blue'", diagnostic.Message);
    }

    [Fact]
    public void MatchInALambdaBody_ALiteralOfTheWrongTypeInASomePayload_IsTRULIC2101()
    {
        // TRULIC2101 stands in for a Roslyn error, which the lambda does not
        // prevent: without it this program fails `trulic compile` with CS0029.
        var diagnostic = Assert.Single(Analyze("""
            module Probe.LambdaSome
            pure Count(os: List<Option<Integer>>): List<Integer> {
              return os.map(o => match o {
                Some(true) => 1
                _ => 0
              });
            }
            """));

        Assert.Equal(DiagnosticCodes.LiteralPatternTypeMismatch, diagnostic.Code);
        Assert.Equal((4, 10), (diagnostic.Location.Line, diagnostic.Location.Column));
        Assert.Equal(
            "Match arm 1 uses a Boolean literal pattern, but 'Some(…)' has type Integer — "
            + "the arm can never match. Use a literal of type Integer, a comparison pattern, "
            + "a guard (`_ when … < …`), or a wildcard (`_`).",
            diagnostic.Message);
    }

    [Fact]
    public void MatchInALambdaBody_ALiteralArmOfTheWrongType_IsTRULIC2101()
    {
        var diagnostic = Assert.Single(Analyze("""
            module Probe.LambdaLiteral
            pure Count(ns: List<Integer>): List<Integer> {
              return ns.map(n => match n {
                true => 1
                _ => 0
              });
            }
            """));

        Assert.Equal(DiagnosticCodes.LiteralPatternTypeMismatch, diagnostic.Code);
        Assert.Equal((4, 5), (diagnostic.Location.Line, diagnostic.Location.Column));
        Assert.Equal(
            "Match arm 1 uses a Boolean literal pattern, but 'n' has type Integer — "
            + "the arm can never match. Use a literal of type Integer, a comparison pattern, "
            + "a guard (`_ when … < …`), or a wildcard (`_`).",
            diagnostic.Message);
    }

    [Fact]
    public void MatchInAPatternPosition_IsNotJudged()
    {
        // The per-match rules ride EvaluatedChildren, not Children: a match
        // written in an arm pattern is not a match the emitter runs.
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            pure Pick(x: Integer, p: String): Integer {
              return match x {
                match x { _ when p == "y" => 1 } => 1
                _ => 0
              };
            }
            """));
    }

    [Fact]
    public void LambdaParameterSubject_IsTRULIC2097()
    {
        // `s` takes the receiver's element type, so the rule reads the union.
        // The guard reads `p`, a String the guard-cover proof cannot state.
        Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            union Status {
              Draft
              Active
              Cancelled
            }
            pure Describe(items: List<Status>, p: String): List<String> {
              return items.map(s => match s {
                Draft => "d"
                Active when p == "y" => "a"
              });
            }
            """));
    }

    [Fact]
    public void ACalleeNameAnImportAlsoDeclares_IsTheLocalFunction()
    {
        // The import's `StatusOf` conflicts with the local one (TRULIC2003),
        // and the bare call is the local function the emitted code calls, so
        // the match is over `Status` and its guarded arm cannot close it.
        var ambiguous = TrulicParser.Parse("""
            module Other.Lib
            union Small {
              Draft
              Active
            }
            pure StatusOf(n: Integer): Small {
              return Small.Draft;
            }
            """);
        var consumer = TrulicParser.Parse("""
            module Test.Guarded
            import Other.Lib
            union Status {
              Draft
              Active
              Cancelled
            }
            pure StatusOf(n: Integer): Status {
              return Status.Draft;
            }
            pure Describe(n: Integer, p: String): String {
              return match StatusOf(n) {
                Draft => "d"
                Active when p == "y" => "a"
              };
            }
            """);
        var symbols = new SymbolTable(consumer.Name);
        symbols.Register(consumer);
        Assert.Contains(
            TransitionAnalyzer.CheckMatchExhaustiveness(consumer, symbols, [consumer, ambiguous]),
            d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
    }

    [Fact]
    public void RejectingCallee_HandlingFormWithAGuardedBinding_IsNotRefused()
    {
        // A `rejects`-bearing callee's call at a match subject is the handling
        // form (language reference §4.2): its arms answer the kinds of the
        // error union and the success value, not the success union's variants.
        // A guarded binding followed by an unguarded one closes the success
        // value, and the kind arm closes the union, so TRULIC2097 must not fire.
        // Typing the subject as the success union would judge these arms
        // against the wrong domain.
        Assert.Empty(GuardedArmErrorsTwoModules("""
            module Test.Guarded
            import Other.Lib
            pure Describe(n: Integer, p: String): String {
              return match Parse(n) {
                Bad(code) => "err"
                status when p == "y" => "guarded"
                status => "ok"
              };
            }
            """, ParseLibrary));
    }

    /// <summary>
    /// Over the handling form a name reads by its case, as in any arm (#1241,
    /// D16): a lowercase name binds the success value whether or not the arm
    /// reads it, and a PascalCase name is a case. A misspelled kind is
    /// therefore a case nothing declares (TRULIC2100) rather than a binding
    /// that matches every value, and the rule that judged a binding by its
    /// reads is gone.
    /// </summary>
    [Theory]
    [InlineData("return match Risky(n) {\n    DivideByZro => 0\n    _ => 1\n  };", "DivideByZro")]
    [InlineData("match Risky(n) {\n    DivideByZero => {\n      return 0;\n    }\n    v => {\n      return 1;\n    }\n  };", null)]
    [InlineData("return match Risky(n) {\n    DivideByZero => 0\n    v => [1].count(x => x > v)\n  };", null)]
    [InlineData("match Risky(n) {\n    DivideByZero => {\n      return 0;\n    }\n    v => {\n      let w = v;\n      return w;\n    }\n  };", null)]
    public void RejectingCallee_AMisspelledKindIsACase_AndABindingIsNeverJudgedByItsReads(string body, string? refused)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Shadow

            error MathError {
              DivideByZero
            }

            pure Risky(n: Integer): Integer
              rejects MathError
              check n != 0 rejects MathError.DivideByZero
            {
              return n;
            }

            pure Host(n: Integer): Integer {
              {{body}}
            }
            """);
        var unknown = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.UnknownVariantPattern)
            .ToList();
        if (refused is null)
        {
            Assert.Empty(unknown);
            return;
        }
        var d = Assert.Single(unknown);
        Assert.StartsWith(
            $"Pattern '{refused}' names nothing: no union declares '{refused}', and match subject 'Risky(n)' "
            + "has type 'Integer'",
            d.Message, StringComparison.Ordinal);
        Assert.Equal((16, 5), (d.Location.Line, d.Location.Column));
    }

    /// <summary>
    /// A variant of the success union written bare over the handling form is
    /// a case of the success value (#1241, D16): it matches that variant, as
    /// it would over a subject of the success type, and binds nothing. A
    /// misspelled one is a case the success union does not declare
    /// (TRULIC2100).
    /// </summary>
    [Fact]
    public void RejectingCallee_ASuccessVariantWrittenBare_MatchesThatVariant()
    {
        var consumer = TrulicParser.Parse("""
            module Test.Guarded
            import Other.Lib
            pure Describe(n: Integer): String {
              return match Parse(n) {
                Bad(code) => "err"
                Draft => "d"
                _ => "other"
              };
            }
            """);
        Assert.DoesNotContain(
            SemanticAnalyzer.Analyze([consumer, TrulicParser.Parse(ParseLibrary)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code.StartsWith("TRULIC2", StringComparison.Ordinal));
    }

    [Fact]
    public void RejectingCallee_AMisspelledSuccessVariant_IsUnknown()
    {
        var consumer = TrulicParser.Parse("""
            module Test.Guarded
            import Other.Lib
            pure Describe(n: Integer): String {
              return match Parse(n) {
                Bad(code) => "err"
                Draf => "d"
                _ => "other"
              };
            }
            """);
        var diagnostic = Assert.Single(
            SemanticAnalyzer.Analyze([consumer, TrulicParser.Parse(ParseLibrary)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Code.StartsWith("TRULIC2", StringComparison.Ordinal));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, diagnostic.Code);
        Assert.StartsWith("Pattern 'Draf' is not a variant of 'Status'", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal((6, 5), (diagnostic.Location.Line, diagnostic.Location.Column));
    }

    private const string ParseLibrary = """
        module Other.Lib
        union Status {
          Draft
          Active
        }
        error ParseError {
          Bad(Code: Integer)
        }
        pure Parse(n: Integer): Status
          rejects ParseError
          check n >= 0
            rejects ParseError.Bad(n)
        {
          return Status.Draft;
        }
        """;

    [Fact]
    public void ConnectiveSubject_OverRefinedBooleanAliases_StaysSilent()
    {
        // Can typing every connective / comparison / `!` as Boolean WITHOUT
        // checking operand typeability fire falsely? The silence corpus for
        // that question, at its strongest
        // legal shape: operands that are not bare `Boolean` but refined
        // aliases of it. The pin holds (the subject IS Boolean), and the
        // unguarded `true`/`false` pair closes the match, so nothing fires.
        //
        // The pin cannot produce a false fire on LEGAL code ONCE THE NAME IT
        // PINS RESOLVES TO THE BUILT-IN: the built-in Boolean is closed by an
        // unguarded `_` or by unguarded `true` AND `false`, and admits no
        // third covering form — no variants, no other literals. An ILL-TYPED
        // operand (`1 && 2`) is not legal code and dies at the host compiler
        // whatever this rule says (measured: TRULIC2097 fires on
        // `match (1 && 2)`, and the program is rejected downstream).
        //
        // That reasoning has a BOUNDARY, and the sibling fixtures below are
        // it: "the built-in" is a claim about a NAME. A `union Boolean`
        // rejected by TRULIC2003 remains bound for stable downstream analysis,
        // where the name resolves to `Yes`/`No`. Synthesised built-in names are
        // declined there.
        //
        // The emit-compile half is deliberately not asserted here: a Boolean
        // match closed by `true`/`false` with no wildcard trips the emitter's
        // unreachable synthesized fallback (CS8510) — a separate gap,
        // corpus-pinned as `probes/602-boolean-match-unreachable-fallback`.
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            type Flag: Boolean
            pure Judge(a: Flag, b: Flag, p: String): Integer {
              return match (a && b) {
                true when p == "y" => 1
                true => 2
                false => 3
              };
            }
            """));
    }

    [Theory]
    // The comparison result, the connective result, and the `!` result — every
    // spelling the resolver synthesises `Boolean` for.
    [InlineData("match (n > 0)")]
    [InlineData("match (n > 0 && n < 9)")]
    [InlineData("match (!(n > 0))")]
    public void SynthesisedBooleanSubject_UnderAShadowingUnion_DoesNotFireFalsely(string subject)
    {
        // The boundary of the decline above. The resolver SYNTHESISES the
        // name `Boolean` for a computed value, and a consumer that re-resolves
        // that bare name in the module's own scope — where a `union Boolean
        // { Yes No }` rejected by TRULIC2003 remains bound — judges the match
        // against `Yes`/`No`. The value is genuinely the host
        // bool and the unguarded `true`/`false` pair closes it, so that is a
        // false, non-overridable TRULIC2097.
        Assert.Empty(GuardedArmErrors($$"""
            module Z.Shadow
            union Boolean { Yes, No }
            pure Describe(n: Integer, p: String): String {
              return {{subject}} {
                _ when p == "y" => "g"
                true => "t"
                false => "f"
              };
            }
            """));
    }

    [Theory]
    // Arithmetic declines when the binder cannot establish owned operand
    // types.
    [InlineData("match (a + b)")]
    public void SynthesisedPrimitiveSubject_UnderAShadowingUnion_DoesNotFireFalsely(string subject)
    {
        // A synthesised primitive name must not be read as the module's
        // same-named union: that is a false TRULIC2097 — the non-overridable
        // refusal — over `a + b`.
        //
        // TRULIC2077 still fires on this row and is deliberately NOT asserted
        // away: it arrives from a different, pre-existing path
        // (`ResolveMatchSubject` strategy 3, which infers a union whose
        // variants are a superset of the arm names when the subject does not
        // type). That inference never consults this index and sits in the
        // WARNING tier where the documented #470 rule allows it. Removing it
        // is an owner-level change to TRULIC2030/2077.
        Assert.DoesNotContain(
            Analyze($$"""
                module Z.ShadowInt
                union Integer { Zero, More }
                pure Describe(a: Integer, b: Integer, p: String): String {
                  return {{subject}} {
                    Zero => "z"
                    _ when p == "y" => "g"
                  };
                }
                """),
            d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
    }

    [Fact]
    public void BuiltInLiteralSubject_ReportsTheGuardedHoleAndAcceptsATotalTwin()
    {
        var source = """
            module Z.ShadowInt
            union Integer { Zero, More }
            pure Describe(p: String): String {
              return match 1 {
                Zero => "z"
                _ when p == "y" => "g"
              };
            }
            """;
        var error = Assert.Single(
            Analyze(source),
            d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.Contains("'1'", error.Message, StringComparison.Ordinal);
        Assert.Equal(new SourceLocation(6, 5), error.Location);

        Assert.DoesNotContain(
            Analyze(source.Replace("_ when p == \"y\" => \"g\"", "_ => \"g\"", StringComparison.Ordinal)),
            d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
    }

    [Fact]
    public void SynthesisedBooleanSubject_WithNoShadowing_StillClosesTheMatch()
    {
        // The silence twin, and the guard against a blanket decline of
        // computed Booleans: with nothing shadowing the name, the subject
        // still types and the unguarded `true`/`false` pair still CLOSES the
        // match, so a guarded arm alongside them stays silent. The companion
        // direction — a genuinely non-total computed Boolean still firing —
        // is pinned by GuardedArm_ComputedSubject_IsDiagnosed_WhenGenuinelyNonTotal
        // and GuardedArm_EveryBooleanYieldingOperator_IsDiagnosed_WhenNonTotal,
        // which are exactly the fixtures that depend on this typing.
        Assert.Empty(GuardedArmErrors("""
            module Z.Plain
            pure Describe(n: Integer, p: String): String {
              return match (n > 0) {
                _ when p == "y" => "g"
                true => "t"
                false => "f"
              };
            }
            """));
    }

    [Fact]
    public void ImportedCalleeReturnTypeName_ReboundHere_DoesNotFireFalsely()
    {
        // The false-fire face at the altitude that shows it. The library
        // returns the BUILT-IN `Boolean`; the consumer retains a
        // `union Boolean { Yes No }` rejected by TRULIC2003. Re-resolving the
        // stored spelling here would add a false, non-overridable TRULIC2097
        // beneath the reservation diagnostic.
        Assert.Empty(GuardedArmErrorsTwoModules("""
            module Z.Consumer
            import Other.Lib { IsReady }
            union Boolean { Yes, No }
            pure Describe(n: Integer, p: String): String {
              return match IsReady(n) {
                _ when p == "y" => "g"
                true => "t"
                false => "f"
              };
            }
            """, """
            module Other.Lib
            pure IsReady(n: Integer): Boolean {
              return true;
            }
            """));
    }

    [Fact]
    public void ImportedCalleeReturnTypeName_SameNameDifferentUnion_DoesNotFireFalsely()
    {
        // The mirror face, with no built-in involved — the one that bites
        // without any shadowing trick. The library's `Status` has two
        // variants and the match covers both unguarded, so it closes the
        // domain the call actually returns. The consumer's own, WIDER
        // `Status` is a different declaration that happens to share a simple
        // name; judging against it manufactured the refusal.
        Assert.Empty(GuardedArmErrorsTwoModules("""
            module Z.Consumer
            import Other.Lib { StatusOf }
            union Status { Draft, Active, Cancelled }
            pure Describe(n: Integer, p: String): String {
              return match StatusOf(n) {
                Draft => "d"
                Active => "a"
                _ when p == "y" => "g"
              };
            }
            """, """
            module Other.Lib
            union Status { Draft, Active }
            pure StatusOf(n: Integer): Status {
              return Status.Draft;
            }
            """));
    }

    [Fact]
    public void EmittingCallee_GuardedMatch_IsJudged()
    {
        // Adjudicated against the EMITTER: a function that directly or
        // transitively emits an intent gets host type DomainOutcome<T>
        // (FunctionEmitter wraps via the InferEmits map), and the call site
        // hoists the call and reads `.Result` (#694) — `match Send(n)` is a
        // switch over a Status. So the index claims the declared T, and a
        // guarded non-total match over it (Cancelled uncovered, Active
        // guarded) is diagnosed in both the direct and the transitive form
        // instead of silently shipping the runtime throw.
        var diags = GuardedArmErrorsTwoModules("""
            module Test.Guarded
            import Other.Lib
            pure DescribeDirect(n: Integer, p: String): String {
              return match Send(n) {
                Draft => "d"
                Active when p == "y" => "a"
              };
            }
            pure DescribeTransitive(n: Integer, p: String): String {
              let s = Relay(n);
              return match s {
                Draft => "d"
                Active when p == "y" => "a"
              };
            }
            """, """
            module Other.Lib
            union Ping {
              Pinged(N: Integer)
            }
            union Status {
              Draft
              Active
              Cancelled
            }
            pure Send(n: Integer): Status {
              emit Ping.Pinged(n);
              return Status.Draft;
            }
            pure Relay(n: Integer): Status {
              return Send(n);
            }
            """);
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.GuardedArmCannotCloseMatch, d.Code));
    }

    [Fact]
    public void CalleeHiddenByASelectiveImport_DoesNotPoisonTheLocalFunction()
    {
        // The visibility twin of ACalleeNameAnImportAlsoDeclares_IsTheLocalFunction: the same
        // two `StatusOf` declarations, but the import lists
        // only the TYPE — the library's `StatusOf` is not visible under any
        // spelling, so it must not double-claim the bare name. The local
        // `StatusOf(n): Status` types the subject, and the guarded non-total
        // match (Cancelled uncovered, Active guarded) is DIAGNOSED instead of
        // silently shipping the runtime throw.
        var diag = Assert.Single(GuardedArmErrorsTwoModules("""
            module Test.Guarded
            import Other.Lib { Small }
            union Status {
              Draft
              Active
              Cancelled
            }
            pure StatusOf(n: Integer): Status {
              return Status.Draft;
            }
            pure Describe(n: Integer, p: String): String {
              return match StatusOf(n) {
                Draft => "d"
                Active when p == "y" => "a"
              };
            }
            """, """
            module Other.Lib
            union Small {
              Draft
              Active
            }
            pure StatusOf(n: Integer): Small {
              return Small.Draft;
            }
            """));
        Assert.Contains("StatusOf(n)", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ImportedCallee_IsResolved_ThroughEveryQualifierSpelling()
    {
        // A call across the import boundary types from the DECLARING module —
        // bare, module-path-qualified, last-segment-qualified.
        var lib = TrulicParser.Parse("""
            module Other.Lib
            union Status {
              Draft
              Active
              Cancelled
            }
            pure StatusOf(n: Integer): Status {
              return Status.Draft;
            }
            """);

        foreach (var spelling in new[] { "StatusOf(n)", "Other.Lib.StatusOf(n)", "Lib.StatusOf(n)" })
        {
            var consumer = TrulicParser.Parse($$"""
                module Test.Guarded
                import Other.Lib
                pure Describe(n: Integer, p: String): String {
                  return match {{spelling}} {
                    Draft => "d"
                    Active when p == "y" => "a"
                  };
                }
                """);
            var symbols = new SymbolTable(consumer.Name);
            symbols.Register(consumer);
            symbols.Register(lib);
            var errors = TransitionAnalyzer
                .CheckMatchExhaustiveness(consumer, symbols, [consumer, lib])
                .Where(d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch)
                .ToList();
            Assert.True(errors.Count == 1, $"expected TRULIC2097 for subject `{spelling}`");
        }
    }

    [Fact]
    public void VariantConstructionSubject_TypesAsItsUnion_NotAsACall()
    {
        // `Status.Draft(1)` is a CallExpr whose target is a qualified path, but
        // it constructs a VARIANT — there is no function to read a return type
        // from. The variant-value widening types it as the UNION it belongs to,
        // so the guarded, non-total match over it (Cancelled uncovered, Active
        // guarded) is DIAGNOSED. Were the subject mistaken for a call it would
        // stay untyped — `Status.Draft` names no function — and this fixture
        // would go silent, so the fire also pins the disambiguation.
        var errors = GuardedArmErrors("""
            module Test.Guarded
            union Status {
              Draft(N: Integer)
              Active
              Cancelled
            }
            pure Describe(p: String): String {
              return match Status.Draft(1) {
                Draft(n) => "d"
                Active when p == "y" => "a"
              };
            }
            """);
        var error = Assert.Single(errors);
        Assert.Contains("Status.Draft(1)", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BystanderUnionDeclaration_DoesNotChangeAnyDiagnosis()
    {
        // THE PROPERTY THAT FAILED. Adding an unrelated union to a module must
        // never change the verdict on a match that does not mention it. The
        // superseded candidate-inference rule violated this: a bystander whose
        // variants happened to be a superset of the arm names silenced the error,
        // and deleting it brought the error back.
        const string body = """
            pure Describe(s: Status, urgent: String): String {
              return match s {
                Draft => "d"
                Active when urgent == "y" => "a"
              };
            }
            """;
        const string statusUnion = """
            union Status {
              Draft
              Active
              Cancelled
            }
            """;
        const string bystander = """
            union Unrelated {
              Draft
              Active
            }
            """;

        var without = GuardedArmErrors($"module Test.Guarded\n{statusUnion}\n{body}");
        var with = GuardedArmErrors($"module Test.Guarded\n{statusUnion}\n{bystander}\n{body}");

        // The match is genuinely non-total (`Cancelled` is guard-only) and the
        // subject IS positively typed, so it fires — in both modules, identically.
        var onlyWithout = Assert.Single(without);
        var onlyWith = Assert.Single(with);
        Assert.Equal(onlyWithout.Message, onlyWith.Message);
    }

    // -----------------------------------------------------------------------
    // Message rendering
    // -----------------------------------------------------------------------

    [Fact]
    public void Message_NamesTheSubjectPath_NotAPlaceholder()
    {
        // Repo convention: the message names the offending thing so the author
        // can locate it. A member path is rendered in full.
        var diag = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            shape Order {
              Total: Integer
            }
            pure Pick(o: Order, p: String): Integer {
              return match o.Total {
                1 => 1
                _ when p == "y" => 3
              };
            }
            """));
        Assert.Equal(
            "Non-exhaustive match on 'o.Total': arm 2 carries a guard, so it cannot close "
            + "the match — when the guard is false no arm matches. Add an unguarded "
            + "wildcard (_) catch-all arm.",
            diag.Message);
        Assert.DoesNotContain("match subject", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NoGuardsAtAll_NonExhaustiveLiteralMatch_DoesNotProduceTRULIC2097()
    {
        // TRULIC2097 stays scoped to the guarded-arm defect (#587). The
        // unguarded literal match is reported too — but by TRULIC2102
        // (#599), a band-2 OVERRIDABLE warning, not by escalating this code.
        // The boundary is asserted in both directions so neither rule can drift
        // into the other's shape: 2097 silent, 2102 present.
        const string source = """
            module Test.Guarded
            pure Name(n: Integer): String {
              return match n {
                1 => "one"
                2 => "two"
              };
            }
            """;
        Assert.Empty(GuardedArmErrors(source));

        var residual = Assert.Single(
            Analyze(source), d => d.Code == DiagnosticCodes.NonExhaustiveValueMatch);
        Assert.Equal(DiagnosticSeverity.Warning, residual.Severity);
    }

    [Fact]
    public void GuardedArm_UnderAnUnguardedWildcard_IsUnreachable_NotReportedTwice()
    {
        // An unguarded `_` closes the match; the later guarded arm is dead and
        // already reported by TRULIC2049. TRULIC2097 must stay silent.
        var diags = Analyze("""
            module Test.Guarded
            pure Pick(n: Boolean, p: String): Integer {
              return match n {
                _ => 1
                _ when p == "y" => 0
              };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.UnreachableMatchArm);
    }
}
