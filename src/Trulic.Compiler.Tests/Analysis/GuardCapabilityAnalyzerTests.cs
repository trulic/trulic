using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2085 (#377, wave 1): capability access (`Moment`, `CauseId`) is
/// forbidden inside a `match` arm's `when` guard. Ordered first-match makes arm
/// order a specification detail, sound only while guards are pure functions of
/// already-bound values.
/// </summary>
public class GuardCapabilityAnalyzerTests
{
    [Fact]
    public void CapabilityInGuard_ProducesTRULIC2085()
    {
        var module = TrulicParser.Parse("""
            module Test.Guard
            union Status { Confirmed(At: Moment), Pending }
            contextual Describe(s: Status): String
              using [Moment] {
              return match s {
                Confirmed(at) when at > Moment => "late"
                _                              => "other"
              };
            }
            """);
        var diags = GuardCapabilityAnalyzer.Analyze(module);

        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.GuardCapabilityAccess);
        Assert.Equal("TRULIC2085", error.Code);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Moment", error.Message);
        Assert.Equal(6, error.Location.Line); // the guard, where Moment is read
        Assert.True(error.Location.Column > 0);
    }

    [Fact]
    public void CauseIdInGuard_ProducesTRULIC2085_NamingIt()
    {
        var module = TrulicParser.Parse("""
            module Test.Guard
            union Status { Confirmed(Owner: Uuid), Pending }
            contextual Describe(s: Status): String
              using [CauseId] {
              return match s {
                Confirmed(owner) when owner == CauseId => "self"
                _                                      => "other"
              };
            }
            """);
        var diags = GuardCapabilityAnalyzer.Analyze(module);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.GuardCapabilityAccess);
        Assert.Contains("CauseId", error.Message);
    }

    [Fact]
    public void GuardOverAlreadyBoundValues_NoDiagnostic()
    {
        // A guard reading only the pattern-bound value and a body-bound capability
        // is fine — the capability was captured before the match.
        var module = TrulicParser.Parse("""
            module Test.Guard
            union Status { Confirmed(At: Moment), Pending }
            contextual Describe(s: Status): String
              using [Moment] {
              let now = Moment;
              return match s {
                Confirmed(at) when at > now => "late"
                _                           => "other"
              };
            }
            """);
        var diags = GuardCapabilityAnalyzer.Analyze(module);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.GuardCapabilityAccess);
    }

    [Fact]
    public void CapabilityOutsideGuard_NoDiagnostic()
    {
        // The capability appears in an arm *body* and in the subject, never in a
        // guard — those are all legal.
        var module = TrulicParser.Parse("""
            module Test.Guard
            union Status { Confirmed(At: Moment), Pending }
            contextual Describe(s: Status): Moment
              using [Moment] {
              return match s {
                Confirmed(at) => at
                _             => Moment
              };
            }
            """);
        var diags = GuardCapabilityAnalyzer.Analyze(module);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.GuardCapabilityAccess);
    }

    [Fact]
    public void CapabilityInGuard_IsNonOverridable()
    {
        // 2085 is fail-closed: the trulic.json severity mechanism must not be
        // able to downgrade it.
        Assert.False(Trulic.Compiler.Config.ConfigSeverityPolicy
            .ConfigSeverityPolicyFunctions.IsOverridable(2, "TRULIC2085"));
    }

    [Fact]
    public void CapabilityInGuard_SurfacedBySemanticAnalyzer()
    {
        var module = TrulicParser.Parse("""
            module Test.Guard
            union Status { Confirmed(At: Moment), Pending }
            contextual Describe(s: Status): String
              using [Moment] {
              return match s {
                Confirmed(at) when at > Moment => "late"
                _                              => "other"
              };
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.GuardCapabilityAccess);
    }
}
