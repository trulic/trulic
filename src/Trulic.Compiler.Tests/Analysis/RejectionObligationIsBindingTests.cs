using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Contract Rejection Obligations are binding: a declared rejection kind with
/// no <c>verify</c> row producing it is
/// <see cref="DiagnosticCodes.MissingRejectionVerification"/> at
/// <see cref="DiagnosticSeverity.Error"/>, for functions. Transition and fact outcomes use the
/// outcome obligation after execution.
/// <para>
/// The severity is the claim, not the code. The obligation shipped for four
/// releases as a warning while four documents said the build failed, and it
/// survived because every existing test asserted only that a diagnostic with
/// this code existed. `Trulic.Cli.Tests.RejectionObligationExitCodeTests`
/// carries the other half — that the severity reaches the exit code.
/// </para>
/// </summary>
public class RejectionObligationIsBindingTests
{
    /// <summary>
    /// A function whose precondition rejects a kind no verify row produces.
    /// </summary>
    private const string FunctionSite = """
        module Test.Obligation.Function

        error DivisionError { DivideByZero }

        pure Ratio(a: Integer, b: Integer): Decimal
          rejects DivisionError
          check b != 0 rejects DivisionError.DivideByZero
          verify "happy only" {
            (1, 4) == 0.25
          }
        {
          return a / b;
        }
        """;

    /// <summary>
    /// A transition entry whose guard rejects a kind no verify row produces.
    /// </summary>
    private const string TransitionSite = """
        module Test.Obligation.Transition

        error DoorError { Blocked(Reason: String) }
        union DoorState { Open, Closed }

        shape Door {
            State: DoorState
            Jammed: Boolean

            transitions on State {
                Close {
                    Open => Closed
                        check !Jammed
                            rejects DoorError.Blocked { Reason: "jammed" }
                            because "A jammed door cannot be closed"
                }

                Open {
                    Closed => Open
                }

                verify "happy only" {
                    Close(Door.Working) is { State: DoorState.Closed }
                }
            }

            example Working {
                State: DoorState.Open
                Jammed: false
            }
        }
        """;

    /// <summary>
    /// A fact whose check rejects a kind no row of facts produces.
    /// Re-expressed from a projection handler's <c>reject</c> (#744, D5).
    /// </summary>
    private const string FactSite = """
        module Test.Obligation.Fact

        error LedgerError { Negative(Amount: Decimal) }
        union LedgerEvent { Debited(Amount: Decimal) }
        shape Ledger {
          Balance: Decimal

          transitions {
            init { Balance: 0.00 }

            LedgerEvent {
              Debited evt: _ => with { Balance: Balance - evt.Amount }
                check evt.Amount <= Balance rejects LedgerError.Negative { Amount: evt.Amount }
            }

            verify "happy only" {
              [ LedgerEvent.Debited { Amount: 0.00 } ] is { Balance: 0.00 }
            }
          }
        }
        """;

    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static string Describe(IEnumerable<Diagnostic> diagnostics) =>
        string.Join("\n", diagnostics.Select(d => $"  {d.Code} {d.Severity}: {d.Message}"));

    public static TheoryData<string, string, string> Sites => new()
    {
        { "function", FunctionSite, "DivideByZero" },
        { "transition", TransitionSite, "Blocked" },
        { "fact", FactSite, "Negative" },
    };

    /// <summary>
    /// Functions retain their static rejection obligation; commands and facts
    /// defer their outcomes until execution.
    /// </summary>
    [Theory]
    [MemberData(nameof(Sites))]
    public void RejectionObligations_UseTheDeclarationOwnersStage(string site, string source, string kind)
    {
        var diagnostics = Analyze(source);
        if (site is "transition" or "fact")
        {
            Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
            return;
        }

        var owed = Assert.Single(
            diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.Equal(DiagnosticSeverity.Error, owed.Severity);
        Assert.Contains(kind, owed.Message, System.StringComparison.Ordinal);
        Assert.True(owed.Location.Line > 0, $"{site}: diagnostic carries no location");
    }

    /// <summary>
    /// The obligation is the ONLY thing wrong with each fixture, so the error
    /// the site reports is the error the severity flip is responsible for. A
    /// fixture that also tripped an unrelated error would make the exit-code
    /// half of this claim vacuous.
    /// </summary>
    [Theory]
    [MemberData(nameof(Sites))]
    public void TheObligation_IsTheOnlyErrorTheFixtureCarries(string site, string source, string kind)
    {
        _ = kind;
        var errors = Analyze(source)
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        Assert.Equal(site == "function" ? 1 : 0, errors.Count);
        Assert.All(errors, error => Assert.Equal(DiagnosticCodes.MissingRejectionVerification, error.Code));
    }

    /// <summary>
    /// Supplying the row clears it: the same fixture with a rejection verify
    /// row analyses clean. Without this, escalating the severity would be
    /// indistinguishable from making the construct illegal.
    /// </summary>
    [Fact]
    public void SupplyingTheRow_ClearsTheObligation()
    {
        const string happyRow = "    (1, 4) == 0.25\n";
        var source = FunctionSite.ReplaceLineEndings("\n").Replace(
            happyRow,
            happyRow + "    (1, 0) rejects DivisionError.DivideByZero\n",
            System.StringComparison.Ordinal);
        Assert.NotEqual(FunctionSite.ReplaceLineEndings("\n"), source);

        var errors = Analyze(source)
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        Assert.True(errors.Count == 0, $"expected a clean analysis, got:\n{Describe(errors)}");
    }
}
