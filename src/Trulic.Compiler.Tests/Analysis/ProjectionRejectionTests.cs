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
        // The validator reads the rewritten program, as SemanticAnalyzer
        // hands it over: a match over a rejecting call handles it only once
        // the rewriter has recorded the handling form.
        var rewritten = UfcsRewriter.RewriteModule(module, symbols);
        return new ContractValidator(symbols).Validate(rewritten).ToList();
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
        // The written union resolves, so the message names both unions.
        Assert.Equal(
            "Rejection 'Nope' is a variant of 'OtherError', not of 'LedgerError', in projection 'Ledger'",
            d.Message);
        Assert.Equal(11, d.Location.Line);
        Assert.Equal(5, d.Location.Column);
    }

    [Fact]
    public void RejectedVariant_SameNamedInAnotherUnion_IsClosedRejectionSetViolation()
    {
        // Two unions may each declare `Boom`. Comparing bare variant names lets
        // `rejects E1` accept `reject E2.Boom`, and the emitter then produces
        // `Result.Error<S, E1>(E2.Boom)` — C# CS1503. The closed set is a set of
        // variants OF ONE UNION, so the comparison is on the resolved owner.
        var diags = Contracts("""
            module Test.P

            error E1 { Boom }

            error E2 { Boom }

            union Ev {
              A(N: Integer)
            }

            shape S { T: Integer }

            projection S handles Ev rejects E1 {
              init { T: 0 }
              when A(evt) { reject E2.Boom; }

              verify "aborts" {
                [ Ev.A { N: 1 } ] rejects E2.Boom
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.ClosedRejectionSetViolation);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Equal(
            "Rejection 'Boom' is a variant of 'E2', not of 'E1', in projection 'S'",
            d.Message);
        // Points at the offending `reject`, not the projection header.
        Assert.Equal(15, d.Location.Line);
        Assert.Equal(17, d.Location.Column);
    }

    [Fact]
    public void UsedRejectionVariant_WithoutVerify_IsAnError()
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
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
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

    // ---- Short-circuit coverage credit (multi-event rejection rows) ---------
    //
    // Under a contract the fold SHORT-CIRCUITS: `Replay` returns the first
    // error verbatim and never applies the remaining events. So a rejection
    // row only proves the prefix of its event list up to and including the
    // first event whose handler is reject-capable — everything after it is
    // provably dead and must not discharge TRULIC3001 for its handler.
    // A non-rejecting (`is`) row is unaffected: every event in it runs.

    [Fact]
    public void RejectionRow_EventsAfterTheRejectingOne_DoNotCreditTheirHandlers()
    {
        var diags = Contracts("""
            module Test.P

            error E1 { Boom }

            union Ev {
              A(N: Integer)
              B(N: Integer)
            }

            shape S { T: Integer }

            projection S handles Ev rejects E1 {
              init { T: 0 }
              when A(evt) { reject E1.Boom; }
              when B(evt) { return state with { T: state.T + evt.N * 7 }; }

              verify "one row claims both" {
                [ Ev.A { N: 1 }, Ev.B { N: 2 } ] rejects E1.Boom
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Equal(
            "Projection 'S' handler for 'B' has non-trivial body but no verify case exercises it",
            d.Message);
        // Points at the `when B` handler, not the header or the verify row.
        Assert.Equal(15, d.Location.Line);
        Assert.Equal(3, d.Location.Column);
    }

    [Fact]
    public void RejectionRow_EveryDeadHandler_IsReported_NotJustTheFirst()
    {
        var diags = Contracts("""
            module Test.P

            error E1 { Boom }

            union Ev {
              A(N: Integer)
              B(N: Integer)
              C(N: Integer)
            }

            shape S { T: Integer }

            projection S handles Ev rejects E1 {
              init { T: 0 }
              when A(evt) { reject E1.Boom; }
              when B(evt) { return state with { T: state.T + evt.N * 7 }; }
              when C(evt) { return state with { T: state.T - evt.N }; }

              verify "one row claims all three" {
                [ Ev.A { N: 1 }, Ev.B { N: 2 }, Ev.C { N: 3 } ] rejects E1.Boom
              }
            }
            """);

        var dead = diags
            .Where(x => x.Code == DiagnosticCodes.MissingHappyPathVerification)
            .OrderBy(x => x.Location.Line)
            .ToList();
        Assert.Equal(2, dead.Count);
        Assert.Contains("handler for 'B'", dead[0].Message);
        Assert.Equal(16, dead[0].Location.Line);
        Assert.Contains("handler for 'C'", dead[1].Message);
        Assert.Equal(17, dead[1].Location.Line);
    }

    [Fact]
    public void RejectionRow_CreditsThePrefixUpToAndIncludingTheRejectingEvent()
    {
        // B cannot reject, so it is guaranteed to run; A is the first
        // reject-capable handler, so it too is guaranteed to be reached.
        // Both are credited — the row needs no companion.
        var diags = Contracts("""
            module Test.P

            error E1 { Boom }

            union Ev {
              A(N: Integer)
              B(N: Integer)
            }

            shape S { T: Integer }

            projection S handles Ev rejects E1 {
              init { T: 0 }
              when A(evt) { reject E1.Boom; }
              when B(evt) { return state with { T: state.T + evt.N * 7 }; }

              verify "runs B, then aborts on A" {
                [ Ev.B { N: 2 }, Ev.A { N: 1 } ] rejects E1.Boom
              }
            }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void NonRejectingRow_CreditsEveryEventInTheList()
    {
        // No short-circuit without a rejection: every event in an `is` row
        // runs, so every handler it names is exercised.
        var diags = Contracts("""
            module Test.P

            error E1 { Boom }

            union Ev {
              A(N: Integer)
              B(N: Integer)
            }

            shape S { T: Integer }

            projection S handles Ev rejects E1 {
              init { T: 0 }
              when A(evt) { reject E1.Boom; }
              when B(evt) { return state with { T: state.T + evt.N * 7 }; }

              verify "folds" {
                [ Ev.B { N: 2 }, Ev.B { N: 3 } ] is { T: 35 }
              }
              verify "aborts" {
                [ Ev.A { N: 1 } ] rejects E1.Boom
              }
            }
            """);

        Assert.Empty(diags);
    }

    [Fact]
    public void RejectionRow_RejectCapabilityThroughACall_AlsoTruncatesCredit()
    {
        // Reject-capability is the same determination TRULIC2095 makes: a
        // `reject` statement OR an unhandled call to a rejecting function.
        var diags = Contracts("""
            module Test.P

            error E1 { Boom }

            union Ev {
              A(N: Integer)
              B(N: Integer)
            }

            shape S { T: Integer }

            pure Risky(n: Integer): Integer
              rejects E1
              check n > 0 rejects E1.Boom
              verify "risky" {
                (1) is 1
                (0) rejects E1.Boom
              }
            { return n; }

            projection S handles Ev rejects E1 {
              init { T: 0 }
              when A(evt) { return state with { T: Risky(evt.N) }; }
              when B(evt) { return state with { T: state.T + evt.N * 7 }; }

              verify "one row claims both" {
                [ Ev.A { N: 1 }, Ev.B { N: 2 } ] rejects E1.Boom
              }
            }
            """);

        var d = Assert.Single(diags, x => x.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.Equal(
            "Projection 'S' handler for 'B' has non-trivial body but no verify case exercises it",
            d.Message);
        Assert.Equal(24, d.Location.Line);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectionRow_RejectCapabilityThroughACivilConversion_TruncatesCreditUnlessHandled(bool handled)
    {
        // A civil conversion that can reject is a rejecting site as a call is:
        // unhandled, it makes the handler reject-capable and the fold stops
        // there; handled by a match, it does not.
        var conversion = "evt.At.at(Zone.Of(\"Europe/Stockholm\"))";
        var value = handled
            ? $"match {conversion} {{\n        SkippedByDaylightSaving => state.W\n        AmbiguousByDaylightSaving => state.W\n        w => w\n      }}"
            : conversion;
        var diags = Contracts($$"""
            module Test.P

            union Ev {
              A(At: LocalDateTime)
              B(N: Integer)
            }

            shape S {
              T: Integer
              W: Instant
            }

            projection S handles Ev rejects DaylightSavingFault {
              init { T: 0, W: Instant("2000-01-01T00:00:00Z") }
              when A(evt) { return state with { W: {{value}} }; }
              when B(evt) { return state with { T: state.T + evt.N * 7 }; }

              verify "one row claims both" {
                [ Ev.A { At: LocalDateTime("2026-03-29T02:30") }, Ev.B { N: 2 } ] rejects DaylightSavingFault.SkippedByDaylightSaving
              }
            }
            """);

        var missing = diags.Where(x => x.Code == DiagnosticCodes.MissingHappyPathVerification
                                       && x.Message.Contains("handler for 'B'", StringComparison.Ordinal));
        if (handled)
            Assert.Empty(missing);
        else
            Assert.Single(missing);
    }
}
