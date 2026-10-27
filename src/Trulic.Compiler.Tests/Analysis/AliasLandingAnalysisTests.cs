using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A landing is a call that can reject (#751, ADR-0040). These tests pin the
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
        Assert.Contains("constrained alias", refusal.Message, System.StringComparison.Ordinal);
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
