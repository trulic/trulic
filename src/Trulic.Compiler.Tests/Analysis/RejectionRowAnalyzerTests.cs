using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The member a <c>rejects</c> expectation names is resolved at check time,
/// against the error channel the subject declares. Two answers ride on that
/// resolution: an owner no visible type declares is refused here rather than by
/// Roslyn (#743), and a payload field is validated against the member the
/// CHANNEL carries, so a second visible error type sharing the member's name
/// changes no answer.
/// </summary>
public class RejectionRowAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source) =>
        RejectionRowAnalyzer.Analyze(TrulicParser.Parse(source), []).ToList();

    private const string TwoErrors = """
        error MyErr { Boom(X: Integer) }
        error Other { Boom(Y: String) }
        """;

    private static string Module(string row, string errors = TwoErrors) => $$"""
        module Probe.Rows
        {{errors}}
        pure F(n: Integer): Integer
          rejects MyErr
          verify "rows" {
            (0) == 0
            {{row}}
          }
        {
          if (n == 1) { reject MyErr.Boom { X: 1 }; }
          return n;
        }
        """;

    /// <summary>
    /// A bare member is a member of the DECLARED channel, so a second visible
    /// error type declaring the same name never makes the spelling ambiguous.
    /// The field then validates against the member the channel carries.
    /// </summary>
    [Fact]
    public void ABareMember_ResolvesInTheDeclaredChannel_SoAForeignFieldIsReported()
    {
        var diagnostic = Assert.Single(Analyze(Module("""(1) rejects Boom { Y: "a" }""")));

        Assert.Equal(DiagnosticCodes.InvalidVariantConstructionField, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "Variant 'MyErr.Boom' has no field 'Y'. Declared fields: X.",
            diagnostic.Message);
        Assert.Equal(8, diagnostic.Location.Line);
    }

    [Fact]
    public void ABareMemberTheChannelDeclares_WithItsOwnField_IsClean()
    {
        Assert.Empty(Analyze(Module("(1) rejects Boom { X: 99 }")));
    }

    [Fact]
    public void AnOwnerNoVisibleTypeDeclares_IsReported()
    {
        var diagnostic = Assert.Single(Analyze(Module("(1) rejects Nonexistent.Whatever")));

        Assert.Equal(DiagnosticCodes.UndefinedType, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "Verify row rejects 'Nonexistent.Whatever', but 'Nonexistent' is not a "
            + "declared error type; function 'F' rejects 'MyErr'.",
            diagnostic.Message);
        Assert.Equal(8, diagnostic.Location.Line);
    }

    [Fact]
    public void AMemberTheChannelDoesNotDeclare_IsReported()
    {
        var diagnostic = Assert.Single(Analyze(Module("(1) rejects Missing")));

        Assert.Equal(DiagnosticCodes.ClosedRejectionSetViolation, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "Rejection 'Missing' is not a variant of 'MyErr' in function 'F'.",
            diagnostic.Message);
        Assert.Equal(8, diagnostic.Location.Line);
    }

    /// <summary>
    /// A member of a DIFFERENT error type is a row that can never hold, not a
    /// malformed program: the manifest fails it and names the declared channel.
    /// Reporting it here as well would refuse a legal, if false, claim.
    /// </summary>
    [Fact]
    public void AMemberOfAnotherVisibleErrorType_IsNotReportedHere()
    {
        Assert.Empty(Analyze(Module("""(1) rejects Other.Boom { Y: "a" }""")));
    }

    /// <summary>
    /// A braced expectation compares the fields it writes, so an omitted field
    /// is not a missing construction field (§6.1.3, §7.5).
    /// </summary>
    [Fact]
    public void APartialBracedPayload_IsClean()
    {
        Assert.Empty(Analyze(Module(
            "(1) rejects Boom { X: 1 }",
            "error MyErr { Boom(X: Integer, Y: Integer) }")));
    }

    [Fact]
    public void APositionalPayloadOfTheWrongArity_IsReported()
    {
        var diagnostic = Assert.Single(Analyze(Module(
            "(1) rejects Boom(1, 2)",
            "error MyErr { Boom(X: Integer) }")));

        Assert.Equal(DiagnosticCodes.PositionalVariantArity, diagnostic.Code);
        Assert.Equal(
            "Variant 'MyErr.Boom' has 1 payload field (X: Integer) but is applied to 2 arguments.",
            diagnostic.Message);
    }

    /// <summary>
    /// A transitions block that rejects no domain error returns the synthesized
    /// <c>InvalidStateError</c> channel, and a row asserting the injected member
    /// resolves in it (#743).
    /// </summary>
    [Fact]
    public void ATransitionRowOverTheSynthesizedChannel_ResolvesItsInjectedMember()
    {
        Assert.Empty(RejectionRowAnalyzer.Analyze(TrulicParser.Parse("""
            module Probe.Synth

            union St {
              A
              B
            }

            shape S {
              Status: St

              example AtA { Status: St.A }
              example AtB { Status: St.B }

              transitions on Status {
                Go() {
                  A => B
                }

                verify "t" {
                  Go(S.AtA) is { Status: St.B }
                  Go(S.AtB) rejects InvalidState
                }
              }
            }
            """), []));
    }

    [Fact]
    public void ATransitionRowNamingNoVisibleType_IsReported()
    {
        var diagnostic = Assert.Single(RejectionRowAnalyzer.Analyze(TrulicParser.Parse("""
            module Probe.SynthBad

            union St {
              A
              B
            }

            shape S {
              Status: St

              example AtA { Status: St.A }
              example AtB { Status: St.B }

              transitions on Status {
                Go() {
                  A => B
                }

                verify "t" {
                  Go(S.AtA) is { Status: St.B }
                  Go(S.AtB) rejects Nonexistent.Whatever
                }
              }
            }
            """), []));

        Assert.Equal(DiagnosticCodes.UndefinedType, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }
}
