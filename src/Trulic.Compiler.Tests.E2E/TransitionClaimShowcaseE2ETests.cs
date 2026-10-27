using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Smt;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The transitions showcase (#744 PR 4) end to end through the proof tier:
/// a union whose states include one with a payload (<c>Cancelled(Reason)</c>),
/// commands with a guarded chain and <c>otherwise rejects</c>, fact groups
/// headed by their union's name, one over a union with a type case
/// (#1241, D8) whose fact is written as its value, a shape that decorates the union's graph
/// with <c>check … because</c>, an arrow that states its own <c>because</c>,
/// and a whole-record read model. Its claims
/// about <c>Pay</c>, <c>== Paid</c> and <c>is Paid</c>, are proven: the
/// solver reads a comparison with a payload-free state as that state's
/// recogniser, and the sampler reads the claim's rows against the
/// transition's own parameters. Both were refused (TRULIC3008).
/// </summary>
public class TransitionClaimShowcaseE2ETests
{
    private const string Showcase = """
        module Shop.Orders

        /// What the payments service tells us. We do not own these: they already happened.
        union PaymentEvent {
          Captured(Amount: Integer)
          Refunded(Amount: Integer)
          Disputed
        }

        /// What the fulfilment saga reports back about a paid order.
        union FulfilmentEvent {
          Dispatched(TrackingRef: String)
          Failed(Reason: String)
        }

        /// A chargeback the card network files. It is a record of its own, so the union holds it as it is.
        shape Chargeback {
          Amount: Integer
        }

        /// What the card network tells us. A type case is named by its type.
        union NetworkEvent(Chargeback) {
          Settled
        }

        /// What an order tells the rest of the system.
        union OrderEvent {
          Paid(Amount: Integer)
          Cancelled(Reason: String)
        }

        /// Why an order command can be refused.
        error OrderError {
          WrongAmount
          EmptyCart
        }

        /// The life of an order. The union owns the graph: every arrow is declared here, once.
        union OrderStatus {
          Draft
          Submitted
          Paid
          Shipped
          Delivered
          Cancelled(Reason: String)
          Refunded

          transitions {
            // The entry: diagrams start here and rows of facts replay from here.
            init Draft

            // ── Commands: requests this block may refuse ──────────────────────────

            // A plain arrow is its own spec: it owes no verify row.
            Submit: Draft => Submitted

            // A guarded chain, read top down. When no guard holds, `otherwise` rejects.
            Pay(amount: Integer) {
              Submitted => Paid when amount > 0
              otherwise rejects OrderError.WrongAmount
            }

            // A requirement link: the docs list this arrow under SHOP-12.
            Ship: Paid => Shipped
              fulfills("SHOP-12")

            Deliver: Shipped => Delivered

            // A source list, and a target that carries a payload.
            Cancel(reason: String): [Draft, Submitted, Paid] => Cancelled(reason)

            // Accept the command and keep the state.
            Remind: [Draft, Submitted] => unchanged
              because "a reminder never changes the order"

            // ── Facts: news from elsewhere; every state takes every variant ───────

            PaymentEvent {
              Captured(c): Submitted => Paid when c.Amount > 0
              Captured: _ => unchanged
              Refunded {
                [Paid, Shipped] => Refunded
                _ => unchanged
              }
              Disputed: _ => unchanged  // seen, deliberately ignored
            }

            // The saga below reports here. The same edge can have a command and a fact.
            FulfilmentEvent {
              Dispatched: Paid => Shipped
              Dispatched: _ => unchanged
              Failed(f): Paid => Cancelled(f.Reason)
              Failed: _ => unchanged
            }

            // A type case is a fact named by its type, bound to the value it holds.
            NetworkEvent {
              Chargeback(cb): [Paid, Shipped] => Refunded when cb.Amount > 0
              Chargeback: _ => unchanged
              Settled: _ => unchanged
            }

            // ── Claims about the graph ───────────────────────────────────────────

            never Shipped => Draft because "a shipped order keeps its history"
            never ever Refunded => Paid because "a refund is final"

            // ── Examples: only where an arrow holds logic ────────────────────────

            verify "paying" {
              Pay(Submitted, 25) == Paid
              Pay(Submitted, 0) rejects OrderError.WrongAmount
              Pay(Draft, 25) rejects NotAllowed
            }

            verify "cancelling" {
              Cancel(Paid, "changed my mind") == Cancelled("changed my mind")
            }

            verify "news from payments" {
              [PaymentEvent.Captured(10)] == Draft
              [PaymentEvent.Disputed, PaymentEvent.Refunded(5)] == Draft
              [PaymentEvent.Captured(10)] from Submitted == Paid
            }

            // Paid is reached only by commands, so a row of facts needs a start state.
            verify "news from fulfilment" {
              [FulfilmentEvent.Failed("no stock")] from Paid == Cancelled("no stock")
            }

            // A type-case fact is written as the value it is.
            verify "news from the card network" {
              [Chargeback { Amount: 5 }] from Paid == Refunded
              [Chargeback { Amount: 0 }] from Paid == Paid
              [Chargeback { Amount: 5 }, NetworkEvent.Settled] == Draft
            }

            // Paid is reached only by commands, so a row of facts needs a start state.

            // A claim for every input, proven by the solver when it can.
            verify "any positive amount pays" forall (amount) where amount > 0 {
              Pay(Submitted, amount) == Paid
            }

            verify "any positive amount is paid" forall (amount) where amount > 0 {
              Pay(Submitted, amount) is Paid
            }
          }
        }

        /// The order record decorates the union's graph: it adds rules, never arrows.
        shape Order {
          Status: OrderStatus
          Total: Integer
          Items: Integer
          PaidAmount: Integer

          check "has-items" Items >= 0 rejects OrderError.EmptyCart

          transitions on Status {
            Submit
              check "not-empty" Items > 0 rejects OrderError.EmptyCart
                because "an empty cart cannot be submitted"

            Pay
              check "exact-amount" amount == Total rejects OrderError.WrongAmount
                because "partial payments are not supported yet"
              with { PaidAmount: amount }

            verify "the order rules" {
              Submit(Order { Status: OrderStatus.Draft, Total: 30, Items: 2, PaidAmount: 0 }) is {
                Status: OrderStatus.Submitted,
              }
              Submit(Order {
                Status: OrderStatus.Draft,
                Total: 30,
                Items: 0,
                PaidAmount: 0,
              }) rejects OrderError.EmptyCart
              Pay(Order { Status: OrderStatus.Submitted, Total: 30, Items: 2, PaidAmount: 0 }, 30) is {
                Status: OrderStatus.Paid,
                PaidAmount: 30,
              }
              Pay(Order {
                Status: OrderStatus.Submitted,
                Total: 30,
                Items: 2,
                PaidAmount: 0,
              }, 20) rejects OrderError.WrongAmount
            }
          }
        }

        /// A read model: the whole record is the state, built only from facts and one command.
        shape PaymentsDashboard {
          Captures: Integer
          Revenue: Integer
          Disputes: Integer

          transitions {
            init { Captures: 0, Revenue: 0, Disputes: 0 }

            Reset: _ => with { Captures: 0, Revenue: 0, Disputes: 0 }

            PaymentEvent {
              Captured(c): _ => with { Captures: Captures + 1, Revenue: Revenue + c.Amount }
              Refunded(r): _ => with { Revenue: Revenue - r.Amount }
              Disputed: _ => with { Disputes: Disputes + 1 }
            }

            verify "a day of payments" {
              [PaymentEvent.Captured(20), PaymentEvent.Captured(5), PaymentEvent.Refunded(5), PaymentEvent.Disputed] is {
                Captures: 2,
                Revenue: 20,
                Disputes: 1,
              }
            }

            verify "reset" {
              Reset(PaymentsDashboard { Captures: 3, Revenue: 9, Disputes: 1 }) is {
                Captures: 0,
                Revenue: 0,
                Disputes: 0,
              }
            }
          }
        }

        /// The warehouse's answer to a reservation.
        union ReserveReply {
          Reserved(ReservationId: Uuid)
          OutOfStock
        }

        /// The carrier's answer. Unknown means the call timed out: it may have booked anyway.
        union BookReply {
          Booked(TrackingRef: String)
          NoCapacity
          Unknown
        }

        /// Wake-ups the saga schedules for itself. They come back as facts, so a late one is harmless.
        union Wakeup {
          Recheck
          Deadline
        }

        /// Where a fulfilment is. Each phase carries the data that phase needs.
        union FulfilmentStatus {
          Reserving
          Booking(ReservationId: Uuid)
          Checking(ReservationId: Uuid, Attempt: Integer)
          Dispatched(TrackingRef: String)
          Abandoned(Reason: String)
          NeedsHuman(ReservationId: Uuid)
        }
        """;

    [Fact]
    public void TheShowcasesClaimsAboutAUnionTransition_AreProven_AndNoneIsRefused()
    {
        var module = TrulicParser.Parse(Showcase);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        var output = ProofConjectureDispatcher.Run([module], ["Orders.trulic"]);

        foreach (var entry in new[]
        {
            "forall_OrderStatus_any_positive_amount_pays",
            "forall_OrderStatus_any_positive_amount_is_paid",
        })
        {
            var claim = Assert.Single(output.Results, r => r.EntryName == entry);
            Assert.True(claim.State == VerificationState.Verified, $"{entry}: {claim.State} {claim.Message}");
        }
        Assert.DoesNotContain(output.Results, r => r.State == VerificationState.Refused);
        Assert.DoesNotContain(output.Diagnostics, d => d.Code == DiagnosticCodes.ForallSamplingRefused);
    }
}
