using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #587: a guarded arm never discharges exhaustiveness. When the guard is false
/// no arm matches and the emitted <c>switch</c> expression throws
/// <c>SwitchExpressionException</c> — an unhandled defect with no Trulic
/// diagnostic. TRULIC2096 makes that shape a compile error.
/// </summary>
public class GuardedArmExhaustivenessTests
{
    private static (FunctionDecl Func, SymbolTable Symbols) ParseFunctionWithSymbols(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return (module.Declarations.OfType<FunctionDecl>().First(), symbols);
    }

    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var (func, symbols) = ParseFunctionWithSymbols(source);
        return TransitionAnalyzer.CheckMatchExhaustiveness(func, symbols);
    }

    private static List<Diagnostic> GuardedArmErrors(string source) =>
        Analyze(source).Where(d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch).ToList();

    // -----------------------------------------------------------------------
    // The issue repro
    // -----------------------------------------------------------------------

    [Fact]
    public void GuardedWildcardFinalArm_BooleanSubject_ProducesTRULIC2096()
    {
        // The exact shape from #587. `compile check` accepted it; the emitted
        // switch expression threw at runtime when `p` was false.
        var diag = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            pure Pick(n: Boolean, p: Boolean): Integer {
              return match n {
                true => 1
                _ when p => 0
              };
            }
            """));

        Assert.Equal("TRULIC2096", diag.Code);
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
            pure Pick(n: Boolean, p: Boolean): Integer {
              return match n {
                true => 1
                _ when p => 0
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
    [InlineData("_ when p => Shape.Circle")]
    // bare variant
    [InlineData("Square when p => Shape.Circle")]
    // positional destructuring
    [InlineData("Square(w) when p => Shape.Circle")]
    // named-record destructuring
    [InlineData("Square { Width: w } when p => Shape.Circle")]
    public void GuardedFinalArm_EveryPatternKind_ProducesTRULIC2096(string finalArm)
    {
        var diags = Analyze($$"""
            module Test.Guarded
            union Shape {
              Circle
              Square(Width: Integer)
            }
            pure Flip(s: Shape, p: Boolean): Shape {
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
        // is reported — the advisory code must not be swallowed by the new error,
        // nor duplicated by it.
        var variantWarning = Assert.Single(
            diags, d => d.Code == DiagnosticCodes.NonExhaustiveVariantMatch);
        Assert.Contains("Square", variantWarning.Message, StringComparison.Ordinal);
        Assert.Equal(DiagnosticSeverity.Warning, variantWarning.Severity);
    }

    [Fact]
    public void GuardedFinalArm_LiteralPattern_ProducesTRULIC2096()
    {
        var diag = Assert.Single(GuardedArmErrors("""
            module Test.Guarded
            pure Name(n: Integer, p: Boolean): String {
              return match n {
                1 => "one"
                2 when p => "two"
              };
            }
            """));
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("match on 'n'", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GuardedArm_StatementPositionMatch_ProducesTRULIC2096()
    {
        // Statement-shaped `match` lowers to a C# switch *statement*, which
        // falls out of the block instead of throwing — the defect is the same
        // (no arm ran) and must be diagnosed identically.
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
            pure First(n: Boolean, p: Boolean): Integer {
              return match n {
                true => 1
                _ when p => 0
              };
            }
            pure Second(n: Boolean, p: Boolean): Integer {
              return match n {
                false => 1
                _ when p => 0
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

    // -----------------------------------------------------------------------
    // Code roots the per-declaration walk never reached (#587)
    // -----------------------------------------------------------------------

    [Fact]
    public void GuardedArm_InRefinedAliasCheck_ProducesTRULIC2096()
    {
        // A refined alias's `check` lowers into its `Create`, but the syntactic
        // tier never walked alias checks — a guarded closing arm there shipped
        // silently. CodeRootEnumerator now drives the walk, so it is covered.
        var module = TrulicParser.Parse("""
            module Test.Guarded
            error AliasError { Bad }
            type Even: Integer
              check match value {
                0 => true
                _ when value > 0 => true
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
    public void GuardedArm_InTransitionArrowCheck_ProducesTRULIC2096()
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
    public void GuardedArm_InProjectionHandler_ProducesTRULIC2096()
    {
        var module = TrulicParser.Parse("""
            module Test.Guarded
            union Ev { Bump(By: Integer) }
            shape Counter {
              Total: Integer
            }
            projection Counter handles Ev {
              init {
                Total: 0,
              }

              when Bump(evt) {
                return state with {
                  Total: match evt.By {
                    0 => state.Total
                    _ when evt.By > 0 => state.Total + evt.By
                  },
                };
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
            pure Pick(n: Boolean, p: Boolean): Integer {
              return match n {
                true => 1
                _ when p => 0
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
            pure Describe(s: Status, p: Boolean): String {
              return match s {
                Draft when p => "urgent draft"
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
            pure Pick(n: Boolean, p: Boolean): Integer {
              return match n {
                _ when p => 9
                true => 1
                false => 0
              };
            }
            """));
    }

    [Fact]
    public void NoGuardsAtAll_NonExhaustiveLiteralMatch_DoesNotProduceTRULIC2096()
    {
        // TRULIC2096 is scoped to the guarded-arm defect (#587). A literal match
        // with no guard at all is a separate, pre-existing gap and is left
        // exactly as it was so this change cannot alter unrelated programs.
        Assert.Empty(GuardedArmErrors("""
            module Test.Guarded
            pure Name(n: Integer): String {
              return match n {
                1 => "one"
                2 => "two"
              };
            }
            """));
    }

    [Fact]
    public void GuardedArm_UnderAnUnguardedWildcard_IsUnreachable_NotReportedTwice()
    {
        // An unguarded `_` closes the match; the later guarded arm is dead and
        // already reported by TRULIC2049. TRULIC2096 must stay silent.
        var diags = Analyze("""
            module Test.Guarded
            pure Pick(n: Boolean, p: Boolean): Integer {
              return match n {
                _ => 1
                _ when p => 0
              };
            }
            """);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.GuardedArmCannotCloseMatch);
        Assert.Contains(diags, d => d.Code == DiagnosticCodes.UnreachableMatchArm);
    }
}
