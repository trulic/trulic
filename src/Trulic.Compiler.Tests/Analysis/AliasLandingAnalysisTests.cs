using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A landing is a call that can reject (#751, ADR-0041). These tests pin the
/// analysis side: an alias's inline rejection is a scoped error member that a
/// <c>rejects</c> clause, a row and a match arm name; a clause joins channels
/// with <c>|</c>; and the contract obligations count the rejection a landing
/// raises. Each rule has a program that passes and one that is refused.
/// </summary>
public class AliasLandingAnalysisTests
{
    private const string Header = """
        module Al.Test

        error MathError {
          DivideByZero
          Overflow
        }

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        """;

    private static IReadOnlyList<Diagnostic> Analyze(string body, string header = Header) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(header + body)]).Diagnostics;

    private static List<Diagnostic> Errors(IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

    private static List<string> Codes(IReadOnlyList<Diagnostic> diagnostics, string code) =>
        diagnostics.Where(d => d.Code == code).Select(d => d.Message).ToList();

    // ---- a landing in a function whose clause carries the rejection --------

    [Fact]
    public void ALanding_UnderAClauseThatCarriesItsRejection_IsClean()
    {
        var diagnostics = Analyze("""
            pure Make(i: Integer): WireId
              rejects WireId.OutOfRange
              verify "lands or rejects" {
                (1) == 1
                (-1) rejects WireId.OutOfRange
              }
            {
              let wire: WireId = i;
              return wire;
            }
            """);

        Assert.Empty(Errors(diagnostics));
        Assert.Empty(Codes(diagnostics, DiagnosticCodes.DeadContractMember));
    }

    [Fact]
    public void ALanding_WhoseRejectionHasNoRow_IsMissingRejectionVerification()
    {
        var diagnostics = Analyze("""
            pure Make(i: Integer): WireId
              rejects WireId.OutOfRange
              verify "lands" {
                (1) == 1
              }
            {
              let wire: WireId = i;
              return wire;
            }
            """);

        var message = Assert.Single(Codes(diagnostics, DiagnosticCodes.MissingRejectionVerification));
        Assert.Contains("WireId.OutOfRange", message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ADeclaredAliasRejection_NothingRaises_IsADeadContractMember()
    {
        var diagnostics = Analyze("""
            pure Unused(i: Integer): Integer
              rejects WireId.OutOfRange
              verify "never lands" {
                (1) == 1
              }
            {
              return i;
            }
            """);

        var dead = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
        Assert.Equal(DiagnosticSeverity.Warning, dead.Severity);
        Assert.Contains("WireId.OutOfRange", dead.Message, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""
        return match w {
          -1 => 5
          _ => w.Value
        };
        """)]
    [InlineData("""
        return table (w) {
          (-1) => 5
          (_) => w.Value
        };
        """)]
    public void ALiteralPatternOverAnAliasSubject_RaisesNothing_SoTheClauseIsDead(string body)
    {
        // A pattern binds; it builds no WireId, so it is no landing in the
        // contract obligations either (#751): the declared rejection is one
        // nothing raises, not one that is raised and owes a row.
        var diagnostics = Analyze($$"""
            pure Pick(w: WireId): Integer
              rejects WireId.OutOfRange
              verify "picks" {
                (1) == 1
                (0) == 0
              }
            {
              {{body}}
            }
            """);

        Assert.Empty(Codes(diagnostics, DiagnosticCodes.MissingRejectionVerification));
        var dead = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.DeadContractMember);
        Assert.Contains("WireId.OutOfRange", dead.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ARejectOutsideTheChannels_IsAClosedRejectionSetViolation()
    {
        var diagnostics = Analyze("""
            pure Outside(i: Integer): Integer
              rejects WireId.OutOfRange
              verify "outside" {
                (1) == 1
                (-1) rejects WireId.OutOfRange
              }
            {
              if (i == 7) {
                reject MathError.Overflow;
              }
              let w: WireId = i;
              return w.Value;
            }
            """);

        var message = Assert.Single(Codes(diagnostics, DiagnosticCodes.ClosedRejectionSetViolation));
        Assert.Contains("Overflow", message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ABareReject_OfTheAliasRejection_IsClean()
    {
        var diagnostics = Analyze("""
            pure BareReject(i: Integer): Integer
              rejects OutOfRange
              verify "bare" {
                (1) == 1
                (-1) rejects OutOfRange
              }
            {
              if (i < 0) {
                reject OutOfRange;
              }
              return i;
            }
            """);

        Assert.Empty(Errors(diagnostics));
    }

    [Fact]
    public void ALanding_InAPrecondition_RaisesOnTheClause_AndOwesARow()
    {
        var diagnostics = Analyze("""
            pure Use(w: WireId): Integer
              verify "use" {
                (WireId(1)) == 1
              }
            {
              return w.Value;
            }

            pure Bounded(i: Integer): Integer
              rejects WireId.OutOfRange | MathError.Overflow
              check Use(i) < 100 rejects MathError.Overflow
              verify "bounded" {
                (1) == 1
                (500) rejects MathError.Overflow
              }
            {
              return i;
            }
            """);

        Assert.Empty(Codes(diagnostics, DiagnosticCodes.DeadContractMember));
        var missing = Assert.Single(Codes(diagnostics, DiagnosticCodes.MissingRejectionVerification));
        Assert.Contains("WireId.OutOfRange", missing, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ALanding_OnAnotherModulesErrorOfTheSameName_IsNotTheClausesRejection()
    {
        var library = TrulicParser.Parse("""
            module Al.Lib

            error MathError {
              Overflow
            }

            type Money: Integer
              check value >= 0 rejects MathError.Overflow
            """);
        var app = TrulicParser.Parse("""
            module Al.App

            import Al.Lib { Money }

            error MathError {
              Overflow
            }

            pure Price(i: Integer): Integer
              rejects MathError
              verify "price" {
                (1) == 1
              }
            {
              let m: Money = i;
              return m.Value;
            }
            """);

        var diagnostics = SemanticAnalyzer.Analyze([library, app]).Diagnostics;

        // The landing rejects with Al.Lib's MathError, which the clause does
        // not carry: it keeps its throw, and Al.App's Overflow is never raised.
        Assert.Empty(Codes(diagnostics, DiagnosticCodes.MissingRejectionVerification));
        Assert.Contains(Codes(diagnostics, DiagnosticCodes.DeadContractMember),
            message => message.Contains("'Overflow'", System.StringComparison.Ordinal));
    }

    // ---- the rejects clause -------------------------------------------------

    [Fact]
    public void ABareName_TwoAliasesDeclare_IsAmbiguous()
    {
        var diagnostics = Analyze("""
            type Port: Integer
              check value >= 0 rejects OutOfRange("a port is not negative")

            pure Make(i: Integer): WireId
              rejects OutOfRange
              verify "lands" {
                (1) == 1
                (-1) rejects OutOfRange
              }
            {
              let wire: WireId = i;
              return wire;
            }
            """);

        var message = Assert.Single(Codes(diagnostics, DiagnosticCodes.AmbiguousRejection));
        Assert.Contains("'WireId'", message, System.StringComparison.Ordinal);
        Assert.Contains("'Port'", message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ABareReject_TwoCarriedOwnersDeclare_IsAmbiguous_NotOutsideTheClause()
    {
        var diagnostics = Analyze("""
            type Port: Integer
              check value >= 0 rejects OutOfRange("a port is not negative")

            pure Make(i: Integer): Integer
              rejects WireId.OutOfRange | Port.OutOfRange
              verify "rejects" {
                (1) == 1
                (-1) rejects WireId.OutOfRange
              }
            {
              if (i < 0) {
                reject OutOfRange;
              }
              return i;
            }
            """);

        Assert.Empty(Codes(diagnostics, DiagnosticCodes.ClosedRejectionSetViolation));
        var message = Assert.Single(Codes(diagnostics, DiagnosticCodes.AmbiguousRejection));
        Assert.Contains("'WireId'", message, System.StringComparison.Ordinal);
        Assert.Contains("'Port'", message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ABareRow_TwoCarriedOwnersDeclare_IsAmbiguous()
    {
        var diagnostics = Analyze("""
            type Port: Integer
              check value >= 0 rejects OutOfRange("a port is not negative")

            pure Make(i: Integer): Integer
              rejects WireId.OutOfRange | Port.OutOfRange
              verify "rejects" {
                (1) == 1
                (-1) rejects OutOfRange
              }
            {
              if (i < 0) {
                reject WireId.OutOfRange;
              }
              let p: Port = i;
              return p.Value;
            }
            """);

        Assert.Contains("Port.OutOfRange", Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.AmbiguousRejection).Help!, System.StringComparison.Ordinal);
    }

    private const string SharedName = """
        error Low {
          Bad
        }

        error High {
          Bad
        }

        type Band: Integer
          check value >= 0 rejects Low.Bad
          check value < 10 rejects High.Bad

        """;

    [Fact]
    public void AMatchOverAnAlias_WhoseOwnersShareAMemberName_TakesQualifiedArms()
    {
        // Low.Bad and High.Bad share a name. A qualified arm names one of
        // them, so the match is the handling form and each arm answers to the
        // owner its qualifier names; neither arm is redundant.
        var diagnostics = Analyze(SharedName + """
            pure Handles(i: Integer): Integer
              verify "handles" {
                (5) == 5
                (-1) == -1
                (20) == -2
              }
            {
              return match Band(i) {
                Low.Bad => -1
                High.Bad => -2
                b => b.Value
              };
            }
            """);

        Assert.Empty(Errors(diagnostics));
        Assert.Empty(Codes(diagnostics, DiagnosticCodes.RedundantVariantMatchArm));
        Assert.Empty(Codes(diagnostics, DiagnosticCodes.NonExhaustiveVariantMatch));
    }

    [Fact]
    public void AMatchOverAnAlias_WhoseOwnersShareAMemberName_MissingOneOwner_IsNotExhaustive()
    {
        var diagnostics = Analyze(SharedName + """
            pure Handles(i: Integer): Integer
              verify "handles" {
                (5) == 5
                (-1) == -1
              }
            {
              return match Band(i) {
                Low.Bad => -1
                b => b.Value
              };
            }
            """);

        Assert.Contains("'High.Bad'", Assert.Single(Codes(diagnostics, DiagnosticCodes.NonExhaustiveVariantMatch)),
            System.StringComparison.Ordinal);
    }

    [Fact]
    public void ABareArm_TwoOwnersDeclare_IsAmbiguous_WithNoCascade()
    {
        // A bare `Bad` names two rejections: TRULIC2170 at the arm, naming
        // both, and nothing that reads the arm as something else.
        var diagnostics = Analyze(SharedName + """
            pure Handles(i: Integer): Integer
              verify "handles" {
                (5) == 5
              }
            {
              return match Band(i) {
                Bad => -1
                High.Bad => -2
                b => b.Value
              };
            }
            """);

        var ambiguous = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.AmbiguousRejection);
        Assert.Contains("'Low'", ambiguous.Message, System.StringComparison.Ordinal);
        Assert.Contains("'High'", ambiguous.Message, System.StringComparison.Ordinal);
        Assert.Equal("Write Low.Bad or High.Bad.", ambiguous.Help);
        Assert.Equal([DiagnosticCodes.AmbiguousRejection, DiagnosticCodes.NonExhaustiveVariantMatch], Errors(diagnostics).Select(d => d.Code));
        Assert.Empty(Codes(diagnostics, DiagnosticCodes.RedundantVariantMatchArm));
    }

    [Theory]
    // `Negative` is the alias's own inline name, and `DivideByZero` a member
    // of MathError the checks do not name: the arm's qualifier says which
    // owner it answers to, never the member name alone.
    [InlineData("MathError.Negative")]
    [InlineData("MathError.DivideByZero")]
    public void AnArm_WhoseQualifierIsAnotherOwner_AnswersToThatOwner(string arm)
    {
        var diagnostics = Analyze($$"""
            type Wire: Integer
              check value >= 0 rejects Negative("a wire is not negative")
              check value < 10 rejects MathError.Overflow

            pure Handles(i: Integer): Integer
              verify "handles" {
                (5) == 5
              }
            {
              return match Wire(i) {
                {{arm}} => -1
                Negative => -3
                MathError.Overflow => -2
                w => w.Value
              };
            }
            """);

        var error = Assert.Single(Errors(diagnostics));
        Assert.Contains("'MathError'", error.Message, System.StringComparison.Ordinal);
        Assert.DoesNotContain("'Wire'", error.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void AnArm_NamingAMemberTheCalleeNeverRejectsWith_IsRefused()
    {
        // The callee's clause names MathError.Overflow alone. DivideByZero is
        // a member of MathError, so the pattern rules passed it, and the arm
        // reached the host compiler as a value where a kind belongs.
        var diagnostics = Analyze("""
            pure F(i: Integer): Integer
              rejects MathError.Overflow
              verify "f" {
                (1) == 1
                (20) rejects MathError.Overflow
              }
            {
              if (i > 10) {
                reject MathError.Overflow;
              }
              return i;
            }

            pure Handles(i: Integer): Integer
              verify "handles" {
                (5) == 5
              }
            {
              return match F(i) {
                MathError.DivideByZero => -1
                MathError.Overflow => -2
                w => w
              };
            }
            """);

        var error = Assert.Single(Errors(diagnostics));
        Assert.Equal(DiagnosticCodes.UnknownVariantPattern, error.Code);
        Assert.Contains("never rejects with", error.Message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void TheAliasName_AsAChannel_IsRefused()
    {
        var diagnostics = Analyze("""
            pure Make(i: Integer): WireId
              rejects WireId
              verify "lands" {
                (1) == 1
                (-1) rejects WireId.OutOfRange
              }
            {
              let wire: WireId = i;
              return wire;
            }
            """);

        var refusal = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UnknownRejectionChannel);
        Assert.Contains("a type with checks, not an error type", refusal.Message, System.StringComparison.Ordinal);
        Assert.Equal("Write WireId.OutOfRange.", refusal.Help);
    }

    [Fact]
    public void AnUnknownAliasRejection_AsAChannel_IsRefused_NamingWhatTheAliasDeclares()
    {
        var diagnostics = Analyze("""
            pure Make(i: Integer): WireId
              rejects WireId.TooLarge
              verify "lands" {
                (1) == 1
              }
            {
              let wire: WireId = i;
              return wire;
            }
            """);

        var refusal = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UnknownRejectionChannel);
        Assert.Contains("TooLarge", refusal.Message, System.StringComparison.Ordinal);
        Assert.Equal("'WireId' declares: OutOfRange.", refusal.Help);
    }

    [Fact]
    public void SeveralChannels_WithSetInclusion_PropagateCleanly()
    {
        var diagnostics = Analyze("""
            pure Make(i: Integer): WireId
              rejects WireId.OutOfRange
              verify "lands or rejects" {
                (1) == 1
                (-1) rejects WireId.OutOfRange
              }
            {
              let wire: WireId = i;
              return wire;
            }

            pure Chain(i: Integer, d: Integer): Integer
              rejects MathError.DivideByZero | WireId.OutOfRange
              verify "chain" {
                (4, 1) == 4
                (4, 0) rejects MathError.DivideByZero
                (-1, 1) rejects WireId.OutOfRange
              }
            {
              if (d == 0) {
                reject MathError.DivideByZero;
              }
              let m = Make(i);
              return m.Value;
            }
            """);

        Assert.Empty(Errors(diagnostics));
    }

    [Fact]
    public void ACallee_WhoseChannelsAreNotIncluded_IsAnIncompatibleRejection()
    {
        var diagnostics = Analyze("""
            pure Make(i: Integer): WireId
              rejects WireId.OutOfRange
              verify "lands or rejects" {
                (1) == 1
                (-1) rejects WireId.OutOfRange
              }
            {
              let wire: WireId = i;
              return wire;
            }

            pure Narrow(i: Integer): Integer
              rejects MathError
              verify "narrow" {
                (4) == 4
              }
            {
              let m = Make(i);
              return m.Value;
            }
            """);

        Assert.NotEmpty(Codes(diagnostics, DiagnosticCodes.IncompatibleRejection));
    }

    // ---- the message is not a payload ---------------------------------------

    [Fact]
    public void ARow_ThatWritesTheMessage_IsRejectionMessageAsPayload()
    {
        var diagnostics = Analyze("""
            pure Make(i: Integer): WireId
              rejects WireId.OutOfRange
              verify "payload" {
                (1) == 1
                (-1) rejects WireId.OutOfRange("a wire id is not negative")
              }
            {
              let wire: WireId = i;
              return wire;
            }
            """);

        var refusal = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.RejectionMessageAsPayload);
        Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
        Assert.Equal("Write `WireId.OutOfRange` without the parentheses.", refusal.Help);
    }

    [Fact]
    public void AnArm_ThatWritesTheMessage_IsRejectionMessageAsPayload()
    {
        var diagnostics = Analyze("""
            pure Direct(i: Integer): Integer
              verify "direct" {
                (5) == 5
              }
            {
              return match WireId(i) {
                WireId.OutOfRange("a wire id is not negative") => -1
                w => w.Value
              };
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.RejectionMessageAsPayload);
    }

    [Fact]
    public void ABareArm_OverARejectingCall_ThatWritesTheMessage_IsRejectionMessageAsPayload()
    {
        var diagnostics = Analyze("""
            pure Make(i: Integer): WireId
              rejects WireId.OutOfRange
              verify "lands or rejects" {
                (1) == 1
                (-1) rejects WireId.OutOfRange
              }
            {
              let wire: WireId = i;
              return wire;
            }

            pure ViaCall(i: Integer): Integer
              verify "via" {
                (5) == 5
              }
            {
              return match Make(i) {
                OutOfRange("x") => -1
                w => w.Value
              };
            }
            """);

        Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.RejectionMessageAsPayload);
    }

    [Fact]
    public void ADeclaredMemberPayload_IsNotAMessage()
    {
        // A declared member with a payload builds it; only an alias's own
        // rejection is named without one.
        var diagnostics = Analyze("""
            error LimitError {
              TooBig(Max: Integer)
            }

            pure Clamp(n: Integer): Integer
              rejects LimitError
              verify "rows" {
                (5) == 5
                (11) rejects LimitError.TooBig(10)
              }
            {
              if (n > 10) {
                reject LimitError.TooBig(10);
              }
              return n;
            }
            """);

        Assert.Empty(Codes(diagnostics, DiagnosticCodes.RejectionMessageAsPayload));
        Assert.Empty(Errors(diagnostics));
    }

    // ---- the handling form --------------------------------------------------

    [Fact]
    public void TheHandlingForm_NeedsNoClause_AndIsLegalInALambda()
    {
        var diagnostics = Analyze("""
            pure Direct(i: Integer): Integer
              verify "direct" {
                (5) == 5
                (-1) == -100
              }
            {
              return match WireId(i) {
                WireId.OutOfRange => -100
                w => w.Value
              };
            }

            pure InLambda(xs: List<Integer>): List<Integer>
              verify "lambda" {
                ([1, -2]) == [1, 0]
              }
            {
              return xs.map(x => match WireId(x) {
                WireId.OutOfRange => 0
                w => w.Value
              });
            }
            """);

        Assert.Empty(Errors(diagnostics));
    }

    // ---- inline names are real members --------------------------------------

    [Fact]
    public void AnInlineName_ThatIsAlsoAVisibleErrorMember_IsADuplicateDeclaration()
    {
        var diagnostics = Analyze("""
            type Money: Decimal
              check value >= 0.0 rejects Overflow("money is not negative")
            """);

        var message = Assert.Single(Codes(diagnostics, DiagnosticCodes.DuplicateDeclaration));
        Assert.Contains("member of error 'MathError'", message, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Value")]
    [InlineData("Create")]
    [InlineData("Rejection")]
    [InlineData("Variants")]
    [InlineData("Money")]
    public void AnInlineName_ThatTheGeneratedAliasHas_IsADuplicateDeclaration(string name)
    {
        var diagnostics = Analyze($$"""
            type Money: Decimal
              check value >= 0.0 rejects {{name}}("money is not negative")
            """);

        var message = Assert.Single(Codes(diagnostics, DiagnosticCodes.DuplicateDeclaration));
        Assert.Contains("already has", message, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ADistinctInlineName_IsClean()
    {
        var diagnostics = Analyze("""
            type Money: Decimal
              check value >= 0.0 rejects Negative("money is not negative")
            """);

        Assert.Empty(Errors(diagnostics));
    }
}
