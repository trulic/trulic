using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #370 — the projection error channel. A projection fold is total unless it
/// opts in with a <c>rejects</c> contract on its header. Without the contract,
/// a reject-capable operation inside <c>init</c> or a <c>when</c> handler
/// (a <c>reject</c> statement, or a call to a function that rejects) is
/// <see cref="DiagnosticCodes.ProjectionRejectionWithoutContract"/>. With it,
/// the same rules a function's rejection contract obeys apply: the union must
/// be an error declaration, callee unions must match
/// (<see cref="DiagnosticCodes.IncompatibleRejection"/>), rejected variants
/// must belong to the declared union
/// (<see cref="DiagnosticCodes.ClosedRejectionSetViolation"/>), each used
/// variant owes a rejection verify
/// (<see cref="DiagnosticCodes.MissingRejectionVerification"/>), and a declared
/// variant no handler produces is a dead contract member
/// (<see cref="DiagnosticCodes.DeadContractMember"/>).
/// </summary>
public class ProjectionRejectionTests
{
    private static List<Diagnostic> TypeCheck(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return new TypeChecker(symbols).Check(module).ToList();
    }

    private static List<Diagnostic> Contracts(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        return new ContractValidator(symbols).Validate(module).ToList();
    }

    // ---- No contract: reject-capable operations are refused -----------------

    [Fact]
    public void Handler_RejectStatement_WithoutContract_IsError()
    {
        var diags = TypeCheck("""
            module Test.P

            error LedgerError { Negative(Amount: Decimal) }
            union LedgerEvent { Debited(Amount: Decimal) }
            shape Ledger { Balance: Decimal }

            projection Ledger handles LedgerEvent {
              init { Balance: 0.00 }
              when Debited(evt) {
                reject LedgerError.Negative { Amount: evt.Amount };
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.ProjectionRejectionWithoutContract);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Equal(
            "Projection 'Ledger' handler for 'Debited' rejects 'LedgerError.Negative', "
            + "but 'Ledger' declares no rejects clause",
            d.Message);
        Assert.Equal(
            "a projection fold is total unless it opts in: "
            + "`projection Ledger handles LedgerEvent rejects LedgerError`",
            d.Help);
        // The diagnostic points at the offending operation, not the header.
        Assert.Equal(10, d.Location.Line);
        Assert.Equal(5, d.Location.Column);
    }

    // The `init` block is the fold's identity element: it takes no event, so
    // there is nothing for a rejection to be about. It stays total whether or
    // not the projection declares a contract — which is what keeps the emitted
    // `Initial` a plain state value rather than a Result the host must unwrap.
    [Theory]
    [InlineData("")]
    [InlineData(" rejects LedgerError")]
    public void InitBlock_CallingARejectingFunction_IsAlwaysError(string contract)
    {
        var diags = TypeCheck($$"""
            module Test.P

            error LedgerError { Negative(Amount: Decimal) }
            union LedgerEvent { Debited(Amount: Decimal) }
            shape Ledger { Balance: Decimal }

            projection Ledger handles LedgerEvent{{contract}} {
              init { Balance: Seed() }
              when Debited(evt) { return state; }
            }

            pure Seed(): Decimal rejects LedgerError { return 0.00; }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.ProjectionRejectionWithoutContract);
        Assert.Equal(
            "Projection 'Ledger' init block calls 'Seed' which rejects 'LedgerError'; "
            + "a projection's initial state must be total",
            d.Message);
        Assert.Equal(
            "the `rejects` contract covers `when` handlers only — the fold's identity "
            + "element takes no event and cannot fail",
            d.Help);
        Assert.Equal(8, d.Location.Line);
    }

    [Fact]
    public void Handler_CallsRejectingFunction_WithoutContract_IsError()
    {
        var diags = TypeCheck("""
            module Test.P

            error MathError { DivideByZero }
            union LedgerEvent { Debited(Amount: Decimal) }
            shape Ledger { Balance: Decimal }

            pure Halve(amount: Decimal): Decimal rejects MathError { return amount; }

            projection Ledger handles LedgerEvent {
              init { Balance: 0.00 }
              when Debited(evt) {
                return state with { Balance: Halve(evt.Amount) };
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.ProjectionRejectionWithoutContract);
        Assert.Equal(
            "Projection 'Ledger' handler for 'Debited' calls 'Halve' which rejects 'MathError', "
            + "but 'Ledger' declares no rejects clause",
            d.Message);
        Assert.Equal(12, d.Location.Line);
    }

    [Fact]
    public void EveryOffendingOperation_IsReported_NotJustTheFirst()
    {
        var diags = TypeCheck("""
            module Test.P

            error LedgerError {
              Negative(Amount: Decimal)
              Overflow
            }
            union LedgerEvent {
              Debited(Amount: Decimal)
              Credited(Amount: Decimal)
            }
            shape Ledger { Balance: Decimal }

            pure Halve(amount: Decimal): Decimal rejects LedgerError { return amount; }

            projection Ledger handles LedgerEvent {
              init { Balance: 0.00 }
              when Debited(evt) {
                reject LedgerError.Negative { Amount: evt.Amount };
              }
              when Credited(evt) {
                return state with { Balance: Halve(evt.Amount) };
              }
            }
            """);

        var offenders = diags
            .Where(x => x.Code == DiagnosticCodes.ProjectionRejectionWithoutContract)
            .OrderBy(x => x.Location.Line)
            .ToList();
        Assert.Equal(2, offenders.Count);
        Assert.Contains("rejects 'LedgerError.Negative'", offenders[0].Message);
        Assert.Contains("calls 'Halve'", offenders[1].Message);
    }

    // ---- With a contract: accepted, and checked like a function's -----------

    [Fact]
    public void Handler_RejectStatement_WithContract_IsAccepted()
    {
        var diags = TypeCheck("""
            module Test.P

            error LedgerError { Negative(Amount: Decimal) }
            union LedgerEvent { Debited(Amount: Decimal) }
            shape Ledger { Balance: Decimal }

            projection Ledger handles LedgerEvent rejects LedgerError {
              init { Balance: 0.00 }
              when Debited(evt) {
                reject LedgerError.Negative { Amount: evt.Amount };
              }
            }
            """);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Handler_CallsFunctionRejectingAnotherUnion_IsIncompatible()
    {
        var diags = TypeCheck("""
            module Test.P

            error LedgerError { Negative(Amount: Decimal) }
            error MathError { DivideByZero }
            union LedgerEvent { Debited(Amount: Decimal) }
            shape Ledger { Balance: Decimal }

            pure Halve(amount: Decimal): Decimal rejects MathError { return amount; }

            projection Ledger handles LedgerEvent rejects LedgerError {
              init { Balance: 0.00 }
              when Debited(evt) {
                return state with { Balance: Halve(evt.Amount) };
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.IncompatibleRejection);
        Assert.Equal(
            "Projection 'Ledger' rejects 'LedgerError' but handler for 'Debited' calls 'Halve' "
            + "which rejects 'MathError'; use match to handle the rejection",
            d.Message);
        Assert.Equal(13, d.Location.Line);
    }

    [Fact]
    public void RejectsClause_NamingANonErrorType_IsTypeMismatch()
    {
        var diags = TypeCheck("""
            module Test.P

            union LedgerEvent { Debited(Amount: Decimal) }
            shape Ledger { Balance: Decimal }
            shape NotAnError { Field: Integer }

            projection Ledger handles LedgerEvent rejects NotAnError {
              init { Balance: 0.00 }
              when Debited(evt) { return state; }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.TypeMismatch);
        Assert.Equal(
            "Projection 'Ledger' rejects type 'NotAnError' which is not an error declaration",
            d.Message);
        Assert.Equal(7, d.Location.Line);
    }

    [Fact]
    public void RejectsClause_NamingAnUndefinedType_IsUndefinedType()
    {
        var diags = TypeCheck("""
            module Test.P

            union LedgerEvent { Debited(Amount: Decimal) }
            shape Ledger { Balance: Decimal }

            projection Ledger handles LedgerEvent rejects Nowhere {
              init { Balance: 0.00 }
              when Debited(evt) { return state; }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.UndefinedType);
        Assert.Contains("'Nowhere'", d.Message);
        Assert.Equal(6, d.Location.Line);
    }

    // ---- Contract obligations (ContractValidator) ---------------------------

    [Fact]
    public void RejectedVariant_OutsideDeclaredUnion_IsClosedRejectionSetViolation()
    {
        var diags = Contracts("""
            module Test.P

            error LedgerError { Negative(Amount: Decimal) }
            error OtherError { Nope }
            union LedgerEvent { Debited(Amount: Decimal) }
            shape Ledger { Balance: Decimal }

            projection Ledger handles LedgerEvent rejects LedgerError {
              init { Balance: 0.00 }
              when Debited(evt) {
                reject OtherError.Nope;
              }
              verify "aborts" {
                [ LedgerEvent.Debited { Amount: 1.00 } ] rejects OtherError.Nope
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.ClosedRejectionSetViolation);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Equal(
            "Rejection 'Nope' is not a variant of 'LedgerError' in projection 'Ledger'",
            d.Message);
    }

    [Fact]
    public void UsedRejectionVariant_WithoutVerify_Warns()
    {
        var diags = Contracts("""
            module Test.P

            error LedgerError { Negative(Amount: Decimal) }
            union LedgerEvent { Debited(Amount: Decimal) }
            shape Ledger { Balance: Decimal }

            projection Ledger handles LedgerEvent rejects LedgerError {
              init { Balance: 0.00 }
              when Debited(evt) {
                reject LedgerError.Negative { Amount: evt.Amount };
              }
              verify "folds" {
                [ LedgerEvent.Debited { Amount: 1.00 } ] is { Balance: 0.00 }
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
        Assert.Equal(
            "Rejection 'Negative' is used in projection 'Ledger' but has no verification",
            d.Message);
    }

    [Fact]
    public void DeclaredVariant_NeverRejected_IsDeadContractMember()
    {
        var diags = Contracts("""
            module Test.P

            error LedgerError {
              Negative(Amount: Decimal)
              Overflow
            }
            union LedgerEvent { Debited(Amount: Decimal) }
            shape Ledger { Balance: Decimal }

            projection Ledger handles LedgerEvent rejects LedgerError {
              init { Balance: 0.00 }
              when Debited(evt) {
                reject LedgerError.Negative { Amount: evt.Amount };
              }
              verify "aborts" {
                [ LedgerEvent.Debited { Amount: 1.00 } ] rejects LedgerError.Negative
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.DeadContractMember);
        Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
        Assert.Equal(
            "Rejection variant 'Overflow' is declared in 'LedgerError' but never used in projection 'Ledger'",
            d.Message);
    }

    [Fact]
    public void RejectionVerify_SatisfiesBothHappyPathAndRejectionObligations()
    {
        // A rejection row exercises the handler (so the happy-path obligation
        // is met by the event list) AND discharges the rejection obligation
        // for the variant it names — exactly how a function's verify rows work.
        var diags = Contracts("""
            module Test.P

            error LedgerError { Negative(Amount: Decimal) }
            union LedgerEvent { Debited(Amount: Decimal) }
            shape Ledger { Balance: Decimal }

            projection Ledger handles LedgerEvent rejects LedgerError {
              init { Balance: 0.00 }
              when Debited(evt) {
                reject LedgerError.Negative { Amount: evt.Amount };
              }
              verify "aborts on debit" {
                [ LedgerEvent.Debited { Amount: 1.00 } ] rejects LedgerError.Negative
              }
            }
            """);

        Assert.Empty(diags);
    }
}
