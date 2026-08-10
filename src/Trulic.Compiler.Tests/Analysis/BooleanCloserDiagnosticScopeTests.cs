using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A widening made for the EMITTER must not move a DIAGNOSTIC's scope
/// (#638 review).
/// <para>
/// This PR taught <c>ClosingArmIndex</c> that an exhausted Boolean domain
/// closes a match, so the emitter stops appending an unreachable fallback.
/// <c>ReachablePrefix</c> read the same index as its diagnostic boundary,
/// which silently stopped TRULIC2087's literal-collision scan at the closing
/// arm: <c>match flag { true =&gt; 1  false =&gt; 2  true =&gt; 3 }</c> lost its
/// fail-closed ERROR and kept only the TRULIC2049 dead-arm warning, on exactly
/// the shape the error exists for.
/// </para>
/// <para>
/// The silence half is asserted beside it: a dead arm after an unguarded
/// WILDCARD must still be warning-only, which is the boundary
/// <c>ReachablePrefix</c> was introduced to keep.
/// </para>
/// </summary>
public class BooleanCloserDiagnosticScopeTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    [Fact]
    public void DuplicateBooleanLiteral_AfterTheCloser_IsDiagnosedAndOnlyAWarning()
    {
        // MEASURED, against the review's claim that this shape lost a
        // fail-closed TRULIC2087: it never had one. `AsCollidableLiteral`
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
        // severity, and `ReachablePrefix`'s boundary is now the WILDCARD alone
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

        var collision = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.LiteralPatternHostCollision);
        Assert.Equal(DiagnosticSeverity.Error, collision.Severity);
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
