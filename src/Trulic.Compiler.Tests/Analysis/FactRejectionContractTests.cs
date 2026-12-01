using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A read model's error channel (#744): a group of facts is total unless a
/// fact opts in with its own <c>check … rejects E.Member</c>, and then the
/// rules a function's rejection contract obeys apply to its facts' checks,
/// over the union the first check names: the union must be an
/// error declaration, a rejected variant must belong to it
/// (<see cref="DiagnosticCodes.ClosedRejectionSetViolation"/>), and a declared
/// variant no fact rejects is a dead contract member
/// (<see cref="DiagnosticCodes.DeadContractMember"/>). A block's
/// <c>init { … }</c> takes no fact, so it stays total whatever the group
/// declares.
/// </summary>
public class FactRejectionContractTests
{
    private static List<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.ToList();

    // A block's `init` is the fold's seed: it takes no fact, so there is
    // nothing for a rejection to be about. It stays total whether or not a
    // fact's check opts the group into a contract, which keeps the emitted
    // `Initial` a plain value rather than a Result the host must unwrap.
    [Theory]
    [InlineData("")]
    [InlineData(" check evt.Amount > 0.00 rejects LedgerError.Negative { Amount: evt.Amount }")]
    public void InitRecord_CallingARejectingFunction_IsAlwaysError(string contract)
    {
        var diags = Analyze($$"""
            module Test.P

            error LedgerError { Negative(Amount: Decimal) }
            union LedgerEvent { Debited(Amount: Decimal) }

            shape Ledger {
              Balance: Decimal

              transitions {
                init { Balance: Seed() }

                LedgerEvent {
                  Debited evt: _ => unchanged{{contract}}
                }
              }
            }

            pure Seed(): Decimal rejects LedgerError
              verify "seed" { () == 0.00 }
            { return 0.00; }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.EffectfulCallInCheckClause);
        Assert.Contains("'Seed'", d.Message, StringComparison.Ordinal);
        Assert.Equal(10, d.Location.Line);
    }

    [Fact]
    public void RejectsClause_NamingANonErrorType_IsTypeMismatch()
    {
        var diags = Analyze("""
            module Test.P

            union LedgerEvent { Debited(Amount: Decimal) }
            shape NotAnError { Field: Integer }

            shape Ledger {
              Balance: Decimal

              transitions {
                init { Balance: 0.00 }

                LedgerEvent {
                  Debited evt: _ => unchanged
                    check evt.Amount > 0.00 rejects NotAnError.Field
                }
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.TypeMismatch);
        Assert.Equal(
            "the `LedgerEvent` facts reject type 'NotAnError', which is not an error declaration",
            d.Message);
        Assert.Equal(14, d.Location.Line);
    }

    [Fact]
    public void RejectsClause_NamingAnUndefinedType_IsUndefinedType()
    {
        var diags = Analyze("""
            module Test.P

            union LedgerEvent { Debited(Amount: Decimal) }

            shape Ledger {
              Balance: Decimal

              transitions {
                init { Balance: 0.00 }

                LedgerEvent {
                  Debited evt: _ => unchanged
                    check evt.Amount > 0.00 rejects Nowhere.Gone
                }
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.UndefinedType);
        Assert.Contains("'Nowhere'", d.Message);
        Assert.Equal(13, d.Location.Line);
    }

    [Fact]
    public void RejectedVariant_OutsideDeclaredUnion_IsClosedRejectionSetViolation()
    {
        var diags = Analyze("""
            module Test.P

            error LedgerError { Negative(Amount: Decimal) }
            error OtherError { Nope }
            union LedgerEvent { Debited(Amount: Decimal) }

            shape Ledger {
              Balance: Decimal

              transitions {
                init { Balance: 0.00 }

                LedgerEvent {
                  Debited evt: _ => with { Balance: Balance - evt.Amount }
                    check evt.Amount >= 0.00 rejects LedgerError.Negative { Amount: evt.Amount }
                    check evt.Amount <= Balance rejects OtherError.Nope
                }

                verify "rows" {
                  [ LedgerEvent.Debited { Amount: 0.00 } ] is { Balance: 0.00 }
                  [ LedgerEvent.Debited { Amount: -1.00 } ] rejects LedgerError.Negative
                  [ LedgerEvent.Debited { Amount: 1.00 } ] rejects OtherError.Nope
                }
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.ClosedRejectionSetViolation);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        // The written union resolves, so the message names both unions.
        Assert.Equal(
            "Rejection 'Nope' is a variant of 'OtherError', not of 'LedgerError', in the facts of `LedgerEvent` in 'Ledger'",
            d.Message);
        // At the check's rejection, not the group's header.
        Assert.Equal((16, 45), (d.Location.Line, d.Location.Column));
    }

    [Fact]
    public void RejectedVariant_SameNamedInAnotherUnion_IsClosedRejectionSetViolation()
    {
        // Two unions may each declare `Boom`. Comparing bare variant names lets
        // `rejects E1` accept `rejects E2.Boom`, and the emitter then produces
        // `Result.Error<S, E1>(E2.Boom)` — C# CS1503. The closed set is a set of
        // variants OF ONE UNION, so the comparison is on the resolved owner.
        var diags = Analyze("""
            module Test.P

            error E1 { Boom }

            error E2 { Boom }

            union Ev {
              A(N: Integer)
            }

            shape S {
              T: Integer

              transitions {
                init { T: 0 }

                Ev {
                  A evt: _ => with { T: T + evt.N }
                    check evt.N > 0 rejects E1.Boom
                    check evt.N < 10 rejects E2.Boom
                }

                verify "rows" {
                  [ Ev.A { N: 1 } ] is { T: 1 }
                  [ Ev.A { N: 0 } ] rejects E1.Boom
                  [ Ev.A { N: 10 } ] rejects E2.Boom
                }
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.ClosedRejectionSetViolation);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Equal(
            "Rejection 'Boom' is a variant of 'E2', not of 'E1', in the facts of `Ev` in 'S'",
            d.Message);
        Assert.Equal((20, 34), (d.Location.Line, d.Location.Column));
    }

    [Fact]
    public void DeclaredVariant_NoFactRejects_IsDeadContractMember()
    {
        var diags = Analyze("""
            module Test.P

            error LedgerError {
              Negative(Amount: Decimal)
              Overflow
            }
            union LedgerEvent { Debited(Amount: Decimal) }

            shape Ledger {
              Balance: Decimal

              transitions {
                init { Balance: 0.00 }

                LedgerEvent {
                  Debited evt: _ => with { Balance: Balance - evt.Amount }
                    check evt.Amount <= Balance rejects LedgerError.Negative { Amount: evt.Amount }
                }

                verify "rows" {
                  [ LedgerEvent.Debited { Amount: 0.00 } ] is { Balance: 0.00 }
                  [ LedgerEvent.Debited { Amount: 1.00 } ] rejects LedgerError.Negative
                }
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.DeadContractMember);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Equal(
            "Rejection variant 'Overflow' is declared in 'LedgerError' but never rejected by the facts of `LedgerEvent` in 'Ledger'",
            d.Message);
        // At the check that names the union: no group head declares it.
        Assert.Equal(17, d.Location.Line);
    }

    [Theory]
    [InlineData("if (evt.Amount > 100) { LedgerError.Overflow } else { LedgerError.Negative }")]
    [InlineData("match evt.Amount { > 100 => LedgerError.Overflow, _ => LedgerError.Negative }")]
    [InlineData("match evt.Amount { amount => table (amount) { (> 100) => LedgerError.Overflow, (_) => LedgerError.Negative } }")]
    public void FactPayloadBranches_CountTheKindsTheirResultsProduce(string payload)
    {
        foreach (var unused in new[] { "", ", Unused" })
        {
            var diagnostics = Analyze($$"""
                module Test.P
                error LedgerError { Negative, Overflow, Odd{{unused}} }
                union LedgerEvent { Debited(Amount: Integer), Credited(Amount: Integer) }

                shape Ledger {
                  Balance: Integer
                  transitions {
                    init { Balance: 0 }
                    LedgerEvent {
                      Credited evt: _ => with { Balance: Balance + evt.Amount }
                        check evt.Amount != 7 rejects LedgerError.Odd
                      Debited evt: _ => with { Balance: Balance - evt.Amount }
                        check evt.Amount <= Balance rejects {{payload}}
                    }
                    verify "rows" {
                      [ LedgerEvent.Credited { Amount: 5 } ] is { Balance: 5 }
                      [ LedgerEvent.Debited { Amount: 0 } ] is { Balance: 0 }
                      [ LedgerEvent.Credited { Amount: 7 } ] rejects LedgerError.Odd
                      [ LedgerEvent.Debited { Amount: 1 } ] rejects LedgerError.Negative
                      [ LedgerEvent.Debited { Amount: 101 } ] rejects LedgerError.Overflow
                    }
                  }
                }
                """);
            var errors = diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();
            if (unused == "")
                Assert.Empty(errors);
            else
            {
                var dead = Assert.Single(errors);
                Assert.Equal(DiagnosticCodes.DeadContractMember, dead.Code);
                Assert.Equal("Rejection variant 'Unused' is declared in 'LedgerError' but never rejected by the facts of `LedgerEvent` in 'Ledger'", dead.Message);
                Assert.Equal(11, dead.Location.Line);
            }
        }
    }
}
