using System.Linq;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Verification.Internal;
using Xunit;

namespace Trulic.Verification.Tests.CoreEvaluation;

/// <summary>A success row checks its result and the events of the call together (#1673): after <c>==</c>, another
/// comparison or <c>is { … }</c>, a missing, extra, reordered or different event fails the row, and so does a wrong
/// result beside the right events. The evaluator and the emitted C# give each row the same verdict.</summary>
public sealed class RowResultAndEventsTests
{
    private const string Charges = """
        module Probe.Charges

        union Ev {
          Seen(N: Integer)
          Done
        }

        shape Bill {
          Total: Integer
          Paid: Boolean
        }

        pure Charge(n: Integer): Bill
        {
          emit Ev.Seen(n)
          emit Ev.Done
          return Bill { Total: n, Paid: true }

          verify "pass" {
            (1) == Bill { Total: 1, Paid: true } emits [Ev.Seen(1), Ev.Done]
            (1) is { Total: 1, Paid: true } emits [Ev.Seen(1), Ev.Done]
            (1) != Bill { Total: 2, Paid: true } emits [Ev.Seen(1), Ev.Done]
          }
          verify "missing" { (1) is { Total: 1 } emits [Ev.Seen(1)] }
          verify "extra" { (1) is { Total: 1 } emits [Ev.Seen(1), Ev.Done, Ev.Done] }
          verify "order" { (1) is { Total: 1 } emits [Ev.Done, Ev.Seen(1)] }
          verify "payload" { (1) is { Total: 1 } emits [Ev.Seen(2), Ev.Done] }
          verify "none" { (1) is { Total: 1 } emits [] }
          verify "result" { (1) is { Paid: false } emits [Ev.Seen(1), Ev.Done] }
          verify "not equal" { (1) != Bill { Total: 1, Paid: true } emits [Ev.Seen(1), Ev.Done] }
        }

        pure Count(n: Integer): Integer
        {
          emit Ev.Seen(n)
          return n

          verify "pass" { (3) > 2 emits [Ev.Seen(3)] }
          verify "result" { (3) > 5 emits [Ev.Seen(3)] }
          verify "payload" { (3) >= 3 emits [Ev.Seen(4)] }
        }
        """;

    [Fact]
    public void EachRowChecksItsResultAndItsEvents_InBothEngines()
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("charges.trulic", Charges)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison is { Ran: true, Compared: 13, Mismatches.Count: 0, Refusals.Count: 0 }, comparison.Report);

        var rows = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default);
        Assert.Equal(
            [
                ("Charge_pass_Case1", VerificationState.Verified),
                ("Charge_pass_Case2", VerificationState.Verified),
                ("Charge_pass_Case3", VerificationState.Verified),
                ("Charge_missing", VerificationState.Failed),
                ("Charge_extra", VerificationState.Failed),
                ("Charge_order", VerificationState.Failed),
                ("Charge_payload", VerificationState.Failed),
                ("Charge_none", VerificationState.Failed),
                ("Charge_result", VerificationState.Failed),
                ("Charge_not_equal", VerificationState.Failed),
                ("Count_pass", VerificationState.Verified),
                ("Count_result", VerificationState.Failed),
                ("Count_payload", VerificationState.Failed),
            ],
            rows.Select(row => (row.Row.Entry.Name, row.Result!.State)));
    }

    private static string Invoices(string returned) => $$"""
        module Probe.Invoices

        entity Invoice {
          Id: Integer
          Paid: Boolean

          example Open {
            Id: 1
            Paid: false
          }

          example Other {
            Id: 2
            Paid: false
          }
        }

        union Payment {
          PaidEvent(Bill: Invoice)
        }

        pure Pay(i: Invoice): Invoice
        {
          emit Payment.PaidEvent(i)
          return {{returned}}

          verify "paid" { (Invoice.Open) is { Paid: true } emits [Payment.PaidEvent(Invoice.Open)] }
          verify "same invoice" { (Invoice.Open) is { Id: 1 } emits [Payment.PaidEvent(Invoice.Open)] }
          verify "other invoice" { (Invoice.Open) is { Id: 1 } emits [Payment.PaidEvent(Invoice.Other)] }
        }
        """;

    /// <summary>An entity compares by identity (ADR-0021), so a pattern checks the field the fix sets. The row fails on
    /// the unchanged invoice and passes after the repair. An event that names an example compares the identity on
    /// purpose, and another invoice fails it.</summary>
    [Theory]
    [InlineData("i", VerificationState.Failed)]
    [InlineData("i with { Paid: true }", VerificationState.Verified)]
    public void APatternChecksTheFieldTheRepairSets_InBothEngines(string returned, VerificationState paid)
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("invoices.trulic", Invoices(returned))]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison is { Ran: true, Compared: 3, Mismatches.Count: 0, Refusals.Count: 0 }, comparison.Report);

        var rows = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default);
        Assert.Equal(
            [paid, VerificationState.Verified, VerificationState.Failed],
            rows.Select(row => row.Result!.State));
    }
}
