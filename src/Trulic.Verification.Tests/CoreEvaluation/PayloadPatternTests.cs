using System.Linq;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Verification.Internal;
using Xunit;

namespace Trulic.Verification.Tests.CoreEvaluation;

/// <summary>The braces of an expected event or rejection hold <c>is { … }</c> items beside plain fields (#1861). A row
/// checks the case, then each plain field by its declared equality, then each item on the held case. The evaluator
/// and the emitted C# give each row the same verdict, also for a case imported from another module.</summary>
public sealed class PayloadPatternTests
{
    private const string Ledger = """
        module Probe.Ledger

        entity Invoice {
          Id: Integer
          Paid: Boolean

          example Open {
            Id: 1
            Paid: false
          }
        }

        union Ledger {
          Posted(Bill: Invoice, Region: String)
          Moved(Bill: Invoice, Region: String)
          Voided(Note: String)
        }

        error Billing {
          Late(Bill: Invoice, Region: String)
          Held(Bill: Invoice, Region: String)
        }
        """;

    private const string Rows = """
        verify "event pass" { (Invoice.Open, "NW", true) == 1 emits [L.Ledger.Posted { Region: "NW", Bill.Paid: false }] }
        verify "event field" { (Invoice.Open, "NW", true) == 1 emits [L.Ledger.Posted { Region: "NW", Bill.Paid: true }] }
        verify "event plain" { (Invoice.Open, "NW", true) == 1 emits [L.Ledger.Posted { Region: "SE", Bill.Paid: false }] }
        verify "event case" { (Invoice.Open, "NW", true) == 1 emits [L.Ledger.Moved { Region: "NW", Bill.Paid: false }] }
        verify "event fieldless case" { (Invoice.Open, "NW", true) == 1 emits [L.Ledger.Voided { Note.Length: > 0 }] }
        verify "event nested" { (Invoice.Open, "NW", true) == 1 emits [L.Ledger.Posted { Bill: { Id: 1, Paid: false } }] }
        verify "rejection pass" { (Invoice.Open, "NW", false) rejects L.Billing.Late { Region: "NW", Bill.Paid: false } }
        verify "rejection field" { (Invoice.Open, "NW", false) rejects L.Billing.Late { Region: "NW", Bill.Paid: true } }
        verify "rejection plain" { (Invoice.Open, "NW", false) rejects L.Billing.Late { Region: "SE", Bill.Paid: false } }
        verify "rejection case" { (Invoice.Open, "NW", false) rejects L.Billing.Held { Region: "NW", Bill.Paid: false } }
        verify "rejection nested" { (Invoice.Open, "NW", false) rejects L.Billing.Late { Bill: { Id: 1, Paid: false } } }
        verify "rejection member" { (Invoice.Open, "NW", false) rejects Late { Region: "NW", Bill.Paid: true } }
        """;

    private static string Payments(string bill, string rows) => $$"""
        module Probe.Payments
        import Probe.Ledger as L

        pure Submit(i: Invoice, region: String, accepted: Boolean): Integer
          rejects Billing
          check accepted rejects L.Billing.Late { Bill: {{bill}}, Region: region }
          check region != "" rejects L.Billing.Held { Bill: {{bill}}, Region: region }
        {
          emit L.Ledger.Posted { Bill: {{bill}}, Region: region }
          return 1

          {{rows}}
        }
        """;

    [Fact]
    public void EachRowChecksTheCaseThenItsFieldsThenItsItems_InBothEngines()
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze(
            [("ledger.trulic", Ledger), ("payments.trulic", Payments("i", Rows))]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison is { Ran: true, Compared: 12, Mismatches.Count: 0, Refusals.Count: 0 }, comparison.Report);

        var rows = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default);
        Assert.Equal(
            [
                ("Submit_event_pass", VerificationState.Verified, null),
                ("Submit_event_field", VerificationState.Failed, "mismatch at events[0].Bill.Paid"),
                ("Submit_event_plain", VerificationState.Failed, "NW"),
                ("Submit_event_case", VerificationState.Failed, "Posted"),
                ("Submit_event_fieldless_case", VerificationState.Failed, "Posted"),
                ("Submit_event_nested", VerificationState.Verified, null),
                ("Submit_rejection_pass", VerificationState.Verified, null),
                ("Submit_rejection_field", VerificationState.Failed, "mismatch at Late.Bill.Paid"),
                ("Submit_rejection_plain", VerificationState.Failed, "NW"),
                ("Submit_rejection_case", VerificationState.Failed, "Late"),
                ("Submit_rejection_nested", VerificationState.Verified, null),
                ("Submit_rejection_member", VerificationState.Failed, "mismatch at Late.Bill.Paid"),
            ],
            rows.Select(row => (row.Row.Entry.Name, row.Result!.State, row.Result.Actual)));
    }

    /// <summary>An item checks the field the repair sets: the row fails on the unpaid invoice and passes once the
    /// function pays it.</summary>
    [Theory]
    [InlineData("i", VerificationState.Failed)]
    [InlineData("i with { Paid: true }", VerificationState.Verified)]
    public void AnItemChecksTheFieldTheRepairSets_InBothEngines(string bill, VerificationState paid)
    {
        var source = Payments(bill, """
            verify "event paid" { (Invoice.Open, "NW", true) == 1 emits [L.Ledger.Posted { Bill.Paid: true }] }
            verify "rejection paid" { (Invoice.Open, "NW", false) rejects L.Billing.Late { Bill.Paid: true } }
            verify "held" { (Invoice.Open, "", true) rejects L.Billing.Held }
            """);
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("ledger.trulic", Ledger), ("payments.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison is { Ran: true, Compared: 3, Mismatches.Count: 0, Refusals.Count: 0 }, comparison.Report);

        var results = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default);
        Assert.Equal([paid, paid, VerificationState.Verified], results.Select(row => row.Result!.State));
    }
    /// <summary>A case written alone reads the payload of the case it names: the event's union, or the member of the
    /// function's rejection channel.</summary>
    [Fact]
    public void ACaseNamedAlone_ChecksItsItems_InBothEngines()
    {
        const string source = """
            module Probe.Alone

            entity Invoice {
              Id: Integer
              Paid: Boolean

              example Open {
                Id: 1
                Paid: false
              }
            }

            union Ledger { Posted(Bill: Invoice, Region: String) }

            error Billing { Late(Bill: Invoice, Region: String) }

            pure Submit(i: Invoice, region: String, accepted: Boolean): Integer
              rejects Billing
              check accepted rejects Billing.Late { Bill: i, Region: region }
            {
              emit Ledger.Posted { Bill: i, Region: region }
              return 1

              verify "event pass" { (Invoice.Open, "NW", true) == 1 emits [Posted { Region: "NW", Bill.Paid: false }] }
              verify "event field" { (Invoice.Open, "NW", true) == 1 emits [Posted { Region: > "A", Bill: { Paid: true } }] }
              verify "rejection pass" { (Invoice.Open, "NW", false) rejects Late { Region: "NW", Bill.Id: >= 1 } }
              verify "rejection field" { (Invoice.Open, "NW", false) rejects Late { Bill.Paid } }
            }
            """;
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("alone.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison is { Ran: true, Compared: 4, Mismatches.Count: 0, Refusals.Count: 0 }, comparison.Report);

        var rows = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default);
        Assert.Equal(
            [
                ("Submit_event_pass", VerificationState.Verified, null),
                ("Submit_event_field", VerificationState.Failed, "mismatch at events[0].Bill.Paid == true"),
                ("Submit_rejection_pass", VerificationState.Verified, null),
                ("Submit_rejection_field", VerificationState.Failed, "mismatch at Late.Bill.Paid"),
            ],
            rows.Select(row => (row.Row.Entry.Name, row.Result!.State, row.Result.Actual)));
    }
    /// <summary>A member alone in a transition row reads the payload of the error the block's checks name.</summary>
    [Fact]
    public void AMemberAloneInATransitionRow_ChecksItsItems_InBothEngines()
    {
        const string source = """
            module Probe.Status

            error PayError { TooBig(Max: Integer, Note: String) }

            union Status {
              Draft
              Paid

              transitions {
                Write: init => Draft
                Pay(amount: Integer): Draft => Paid
                  check amount < 100 rejects PayError.TooBig { Max: 100, Note: "big" }

                verify "pay" {
                  Pay(Draft, 5) == Status.Paid
                  Pay(Draft, 500) rejects TooBig { Note: "big", Max: < 1000 }
                  Pay(Draft, 500) rejects TooBig { Max: > 1000 }
                }
              }
            }
            """;
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("status.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison is { Ran: true, Compared: 3, Mismatches.Count: 0, Refusals.Count: 0 }, comparison.Report);

        var results = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default);
        Assert.Equal(
            [(VerificationState.Verified, null), (VerificationState.Verified, null), (VerificationState.Failed, "mismatch at TooBig.Max > 1000")],
            results.Select(row => (row.Result!.State, row.Result.Actual)));
    }
    /// <summary>A member alone in a row of facts reads the payload of the error its fact group names, apart from the
    /// commands' error, also when both errors declare the member.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMemberAloneInARowOfFacts_ChecksItsGroupsPayload_InBothEngines(bool withCommand)
    {
        var command = withCommand
            ? """
                Pay(amount: Integer): Draft => Paid
                  check amount < 100 rejects PayError.TooBig { Max: 100, Note: "limit" }

              """
            : "";
        var commandRows = withCommand
            ? """
                  Pay(Draft, 100) rejects TooBig { Note: "limit", Max: < 1000 }
                  Pay(Draft, 100) rejects TooBig { Max: > 1000 }

              """
            : "";
        var source = $$"""
            module Probe.Recorded

            error PayError { TooBig(Max: Integer, Note: String) }

            error FactError { TooBig(Limit: Integer) }

            union PaymentEvent { Charged(Amount: Integer) }

            union Status {
              Draft
              Paid

              transitions {
                init Draft
            {{command}}
                PaymentEvent {
                  Charged p: Draft => Paid
                    check p.Amount < 100 rejects FactError.TooBig { Limit: 100 }
                  Charged: _ => unchanged
                }

                verify "rows" {
            {{commandRows}}
                  [PaymentEvent.Charged(5)] == Status.Paid
                  [PaymentEvent.Charged(100)] rejects TooBig { Limit: < 1000 }
                  [PaymentEvent.Charged(100)] rejects TooBig { Limit: > 1000 }
                }
              }
            }
            """;
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("recorded.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        var expected = (withCommand
                ? new (VerificationState, string?)[]
                {
                    (VerificationState.Verified, null),
                    (VerificationState.Failed, "mismatch at TooBig.Max > 1000"),
                }
                : [])
            .Concat([
                (VerificationState.Verified, null),
                (VerificationState.Verified, null),
                (VerificationState.Failed, "mismatch at TooBig.Limit > 1000"),
            ]).ToList();
        Assert.True(comparison.Ran && comparison.Compared == expected.Count && comparison is { Mismatches.Count: 0, Refusals.Count: 0 }, comparison.Report);

        var results = CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default);
        Assert.Equal(expected, results.Select(row => (row.Result!.State, row.Result.Actual)));
    }
}
