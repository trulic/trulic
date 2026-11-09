using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A widening made for the EMITTER must not move a DIAGNOSTIC's scope.
/// <para>
/// <c>ClosingArmIndex</c> knows that an exhausted Boolean domain closes a
/// match, so the emitter appends no unreachable fallback. If
/// <c>ReachablePrefix</c> read the same index as its diagnostic boundary,
/// TRULIC2087's literal-collision scan would silently stop at the closing
/// arm, and a duplicate literal behind it would lose its fail-closed ERROR on
/// exactly the shape the error exists for.
/// </para>
/// <para>
/// The silence half is asserted beside it: a dead arm after an unguarded
/// WILDCARD must still be warning-only, which is the boundary
/// <c>ReachablePrefix</c> exists to keep.
/// </para>
/// </summary>
public class BooleanCloserDiagnosticScopeTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    [Fact]
    public void DuplicateBooleanLiteral_AfterTheCloser_IsDiagnosedAndOnlyAWarning()
    {
        // This shape has no fail-closed TRULIC2087 to lose. `AsCollidableLiteral`
        // admits String and Decimal only — the two whose equality has a
        // surprising rule worth an error — so a Boolean subject's literal arms
        // are outside TRULIC2087's domain by construction, and outside
        // TRULIC2086's too (`VariantName` is null for a literal). The Boolean
        // closer therefore cannot narrow either scan: the sets are disjoint.
        // What the shape does get is the correct answer — the dead arm is
        // named by TRULIC2049 and the program is not refused.
        var diagnostics = Analyze("""
            module Test.BoolCloser

            pure Pick(flag: Boolean): Integer
              verify "rows" {
                (true) == 1
                (false) == 2
              }
            {
              return match flag {
                true => 1
                false => 2
                true => 3
              };
            }
            """);

        var dead = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.UnreachableMatchArm);
        Assert.Equal(DiagnosticSeverity.Warning, dead.Severity);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void StringLiteralCollision_IsStillAFailClosedError()
    {
        // The fail-closed path itself, unaffected: TRULIC2087 keeps its error
        // severity, and `ReachablePrefix`'s boundary is the WILDCARD alone
        // so no future closer widening can truncate this scan.
        var diagnostics = Analyze("""
            module Test.StringCollision

            pure Pick(s: String): Integer
              verify "rows" {
                ("a") == 1
              }
            {
              return match s {
                "a" => 1
                "a" => 2
                _ => 0
              };
            }
            """);

        // The COMPLETE error set, not a filtered single: a fail-closed refusal
        // that arrived alongside an unrelated error, or attached to the wrong
        // arm, or stopped naming the colliding literal, would satisfy a
        // filtered assertion unchanged — and TRULIC2087's precision on a
        // duplicate literal is a load-bearing claim.
        var errors = diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        var collision = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.LiteralPatternHostCollision, collision.Code);

        // The SECOND `"a"`, at line 10 — the duplicate, not the arm that first
        // claimed the literal. Reading the boundary from the emission closer
        // would truncate this scan before it, which is the defect the assertion
        // exists to catch, and only the location can tell the two arms apart.
        Assert.Equal(10, collision.Location.Line);
        Assert.Equal(5, collision.Location.Column);
        Assert.Contains("\"a\"", collision.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DecimalCollision_AfterAnIntervalCover_IsStillFailClosed()
    {
        var diagnostics = Analyze("""
            module Test.IntervalCloser
            pure Pick(d: Decimal): Integer {
              return match d {
                >= 0.0 => 1
                < 0.0 => 2
                1.0 => 3
                1.00 => 4
              };
            }
            """);

        var collision = Assert.Single(
            diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.LiteralPatternHostCollision);
        Assert.Equal(DiagnosticSeverity.Error, collision.Severity);
        Assert.Contains("(1.0 and 1.00)", collision.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IntegerIntervalCloser_NamesTheActualDomain()
    {
        var diagnostics = Analyze("""
            module Test.IntervalReason
            pure Pick(n: Integer): Integer {
              return match n {
                > 0 => 1
                <= 0 => 2
                _ => 3
              };
            }
            """);

        var dead = Assert.Single(
            diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.UnreachableMatchArm);
        Assert.Equal(
            "Match arm 3 is unreachable because arms 1-2 cover every value of 'Integer'",
            dead.Message);
    }

    [Fact]
    public void DeadArm_AfterAnUnguardedWildcard_StaysWarningOnly()
    {
        // The boundary ReachablePrefix genuinely owns: a catch-all is a
        // deliberate close, so a collision behind it must not be escalated.
        var diagnostics = Analyze("""
            module Test.WildcardCloser

            pure Pick(n: Integer): Integer
              verify "rows" {
                (1) == 1
              }
            {
              return match n {
                1 => 1
                _ => 0
                1 => 3
              };
            }
            """);

        Assert.DoesNotContain(
            diagnostics, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
        Assert.DoesNotContain(
            diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }
}
