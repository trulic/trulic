using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// TRULIC2085 (#377, wave 1): contextual capability access is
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
        // Scope-agnostic guidance — this analyzer also runs for transition
        // guards, where "function body" would be wrong.
        Assert.DoesNotContain("function body", error.Message);
        Assert.Contains("before the match", error.Message);
    }

    [Fact]
    public void CapabilityInTransitionGuard_ProducesTRULIC2085_ScopeAgnosticMessage()
    {
        // The analyzer also runs for shape/entity transition guards, which have
        // no function body — the message must not say "function body".
        var module = TrulicParser.Parse("""
            module Test.TGuard
            union Status { Draft, Active }
            error E { Bad }
            shape Order {
              Status: Status
              Deadline: Moment
              transitions on Status {
                using [Moment]
                Go() {
                  Draft => Active
                    with { Deadline: match Status { Active when Deadline > Moment => Deadline, _ => Moment } }
                }
              }
            }
            """);
        var diags = GuardCapabilityAnalyzer.Analyze(module);
        var error = Assert.Single(diags, d => d.Code == DiagnosticCodes.GuardCapabilityAccess);
        Assert.Contains("Moment", error.Message);
        Assert.DoesNotContain("function body", error.Message);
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
    public void CollationInGuard_ProducesTRULIC2085_NamingIt()
    {
        var module = TrulicParser.Parse("""
            module Test.CollationGuard
            contextual Describe(n: Integer): String
              using [Collation] {
              return match n {
                _ when Collation == Collation => "ordered"
              };
            }
            """);

        var errors = GuardCapabilityAnalyzer.Analyze(module)
            .Where(diagnostic => diagnostic.Code == DiagnosticCodes.GuardCapabilityAccess)
            .ToList();
        Assert.Equal(2, errors.Count);
        Assert.All(errors, error => Assert.Contains("Collation", error.Message));
        Assert.Equal(
            [new Ast.SourceLocation(5, 12), new Ast.SourceLocation(5, 25)],
            errors.Select(error => error.Location).ToList());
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

    // The parser spells `CauseId.text` as one dotted name, not as a member
    // access over an identifier, so the capability read is the HEAD of a
    // qualified name. It is the same read and the same refusal.
    [Fact]
    public void CapabilityAsTheHeadOfADottedName_InGuard_ProducesTRULIC2085()
    {
        var module = TrulicParser.Parse("""
            module Test.Guard
            union Status { Confirmed(Owner: String), Pending }
            contextual Describe(s: Status): Integer
              using [CauseId] {
              return match s {
                Confirmed(owner) when owner == CauseId.text => 1
                _ => 2
              };
            }
            """);
        var error = Assert.Single(
            GuardCapabilityAnalyzer.Analyze(module), d => d.Code == DiagnosticCodes.GuardCapabilityAccess);
        Assert.Contains("'CauseId'", error.Message);
        Assert.Equal(6, error.Location.Line);
        Assert.Equal(36, error.Location.Column);
    }

    // The silence side of the dotted-name read: a dotted name whose head is
    // not a capability in scope, the capability outside the guard, and a
    // capability the scope does not hold.
    [Theory]
    [InlineData("using [CauseId]", "when s == Status.Pending", "CauseId.text")]
    [InlineData("using [CauseId]", "when owner == \"x\"", "CauseId.text")]
    [InlineData("", "when owner == CauseId.text", "\"x\"")]
    public void DottedNameInGuard_NotACapabilityRead_IsSilent(string usingClause, string guard, string body)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Guard
            union Status { Confirmed(Owner: String), Pending }
            contextual Describe(s: Status): String
              {{usingClause}} {
              return match s {
                Confirmed(owner) {{guard}} => {{body}}
                _ => "other"
              };
            }
            """);
        Assert.DoesNotContain(
            GuardCapabilityAnalyzer.Analyze(module), d => d.Code == DiagnosticCodes.GuardCapabilityAccess);
    }

    // A PascalCase name in a pattern is a case (#1241, D16), so an arm can
    // no longer bind a name spelled like the capability: `Wrap(CauseId)`
    // binds nothing, and the guard reads the capability, bare or as the head
    // of a dotted name. A lowercase binder is the value the guard reads.
    [Theory]
    [InlineData("union Slot { Empty, Wrap(Value: W) }", "Wrap(CauseId) when CauseId.text == \"x\" => 1", true)]
    [InlineData("union Slot { Empty, Wrap(Value: String) }", "Wrap(CauseId) when CauseId.text == \"x\" => 1", true)]
    [InlineData("union Slot { Empty, Wrap(Value: W) }", "Wrap(causeId) when causeId.Text == \"x\" => 1", false)]
    [InlineData("union Slot { Empty, Wrap(Value: String) }", "Wrap(causeId) when causeId == \"x\" => 1", false)]
    public void ANameSpelledLikeTheCapability_InAPayload_IsACase_SoTheGuardReadsTheCapability(
        string union, string arm, bool reads)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Guard
            shape W { Text: String }
            {{union}}
            contextual F(s: Slot): Integer
              using [CauseId] {
              return match s {
                {{arm}}
                _ => 2
              };
            }
            """);
        var fired = GuardCapabilityAnalyzer.Analyze(module)
            .Any(d => d.Code == DiagnosticCodes.GuardCapabilityAccess);
        Assert.Equal(reads, fired);
    }

    [Fact]
    public void DottedCapabilityInArmBody_GuardOverOtherValues_IsSilent()
    {
        var module = TrulicParser.Parse("""
            module Test.Guard
            union Status { Confirmed(Owner: String), Pending }
            shape Cfg { Name: String }
            contextual F(s: Status, c: Cfg): String
              using [CauseId] {
              return match s {
                Confirmed(owner) when owner == c.Name && s != Status.Pending => CauseId.text
                _ => "other"
              };
            }
            """);
        Assert.DoesNotContain(
            GuardCapabilityAnalyzer.Analyze(module), d => d.Code == DiagnosticCodes.GuardCapabilityAccess);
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
