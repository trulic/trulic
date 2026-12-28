using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>What a claim uses decides whether it still says the same: the declarations that its names resolve to, and the own code of
/// each one below them.</summary>
public sealed partial class CompareCommandTests
{
    private const string Imports = """
        module Test.Big

        const Limit: Integer = 10

        module Test.Small

        const Limit: Integer = 5

        module Test.Fees

        import Test.Big as R

        pure Fee(kg: Integer): Integer {
          return kg > 20 ? 12 : 5

          verify "fee" {
            (20) == 5
            (21) == 12
          }

          verify "light" forall (kg) where kg <= R.Limit {
            (kg) == 5
          }
        }

        """;

    private const string CheckedImports = """
        module Test.Big

        const Limit: Integer = 10

        module Test.Small

        const Limit: Integer = 5

        module Test.Fees

        import Test.Big as R

        error FeeError {
          TooHeavy
        }

        pure Fee(kg: Integer): Integer rejects FeeError
          check kg <= R.Limit rejects FeeError.TooHeavy
        {
          return 5

          verify "fee" {
            (5) == 5
            (10) == 5
            (11) rejects TooHeavy
          }

          verify "price" forall (kg) {
            (kg) == 5
          }
        }

        """;

    private const string SameNames = """
        module Test.Fees

        const Limit: Integer = 5

        pure Cap(): Integer {
          return Limit

          verify "cap" {
            () > 0
          }
        }

        shape Order {
          Limit: Integer
        }

        pure Fee(order: Order): Integer {
          return order.Limit <= 10 ? 5 : 12

          verify "fee" {
            (Order { Limit: 5 }) == 5
            (Order { Limit: 11 }) == 12
          }

          verify "low" forall (order: Order) where order.Limit <= 10 {
            (order) == 5
          }
        }

        """;

    private const string Tiers = """
        module Test.Fees

        enum Tier { Bronze, Silver, Gold }

        pure IsLight(t: Tier): Boolean {
          let low = t == Tier.Bronze
          if (low) {
            return true
          }
          if (t == Tier.Silver) {
            return true
          }
          return false

          verify "light" {
            (Tier.Bronze) == true
            (Tier.Silver) == true
            (Tier.Gold) == false
          }
        }

        pure Fee(t: Tier): Integer {
          return t == Tier.Gold ? 12 : 5

          verify "fee" {
            (Tier.Bronze) == 5
            (Tier.Gold) == 12
          }

          verify "light tiers" forall (t) where IsLight(t) {
            (t) == 5
          }
        }

        """;

    private const string Areas = """
        module Test.Fees

        enum Area { A, B, C }

        error FeeError { TooFar }

        pure Fee(area: Area): Integer rejects FeeError {
          let far = area == Area.C
          if (far) {
            reject TooFar
          }
          return 5

          verify "fee" {
            (Area.A) == 5
            (Area.B) == 5
            (Area.C) rejects TooFar
          }

          verify "flat" forall (area) {
            (area) == 5
          }
        }

        """;

    private const string Floors = """
        module Test.Fees

        const Floor: Integer = 4

        pure Fee(kg: Integer): Integer {
          return kg > 20 ? 12 : 5

          verify "fee" {
            (20) == 5
            (21) == 12
          }

          verify "floor" forall (kg) {
            (kg) > Floor
          }
        }

        """;

    private const string Payloads = """
        module Test.Fees

        error FeeError {
          Bad(Code: Integer)
          Other
        }

        pure Fee(kg: Integer): Integer rejects FeeError {
          if (kg == 99) {
            reject FeeError.Other
          }
          if (kg == 98) {
            reject FeeError.Bad(9)
          }
          if (kg < 0) {
            reject FeeError.Bad(1)
          }
          return kg > 20 ? 12 : 5

          verify "fee" {
            (20) == 5
            (21) == 12
            (-1) rejects FeeError.Bad { Code: 1 }
            (0) == 5
            (97) == 12
            (100) == 12
            (98) rejects FeeError.Bad { Code: 9 }
            (99) rejects FeeError.Other
          }
        }

        """;

    private const string Events = """
        module Test.Payments

        union PaymentEvent {
          Captured(Id: Integer, Fee: Integer)
        }

        union PayState {
          Authorized
          Captured
        }

        entity Payment {
          Id: Integer
          Status: PayState

          transitions on Status {
            init Authorized

            Capture(amount: Integer): Authorized => Captured
              emits PaymentEvent.Captured { Id: Id, Fee: amount * 2 }

            verify "a capture" {
              Capture(Payment { Id: 1, Status: PayState.Authorized }, 5) is { Status: PayState.Captured } emits [PaymentEvent.Captured { Id: 1, Fee: 10 }]
              Capture(Payment { Id: 2, Status: PayState.Authorized }, 7) is { Status: PayState.Captured } emits [PaymentEvent.Captured { Id: 2, Fee: 14 }]
            }
          }
        }

        """;

    private const string TwoEvents = """
        module Test.Payments

        union PaymentEvent {
          Captured(Id: Integer, Fee: Integer)
        }

        union PayState {
          Authorized
          Captured
        }

        entity Payment {
          Id: Integer
          Status: PayState

          transitions on Status {
            init Authorized

            Capture(amount: Integer): Authorized => Captured
              emits PaymentEvent.Captured { Id: Id, Fee: amount }
              emits PaymentEvent.Captured { Id: Id + 1, Fee: amount * 2 }

            verify "a capture" {
              Capture(Payment { Id: 1, Status: PayState.Authorized }, 5) is { Status: PayState.Captured } emits [PaymentEvent.Captured { Id: 1, Fee: 5 }, PaymentEvent.Captured { Id: 2, Fee: 10 }]
              Capture(Payment { Id: 2, Status: PayState.Authorized }, 7) is { Status: PayState.Captured } emits [PaymentEvent.Captured { Id: 2, Fee: 7 }, PaymentEvent.Captured { Id: 3, Fee: 14 }]
            }
          }
        }

        """;

    private const string Secrets = """
        module Test.Fees

        tag Secret redacts

        @Secret
        const Pin: Integer = 9000

        type Low: Integer
          check value <= Pin rejects TooMuch

          verify "low" {
            (1) == 1
            (Pin) == Pin
            (Pin + 1) rejects Low.TooMuch
          }

        @Secret
        pure Score(n: Integer): Integer {
          return n * 7

          verify "scores" {
            (1) == 7
          }
        }

        pure Fee(kg: Low): Integer {
          return 5

          verify "fee" {
            (20) == 5
          }

          verify "flat" forall (kg) {
            (kg) == 5
          }
        }

        """;

    private const string HiddenRule = """
        module Test.Fees

        tag Secret redacts

        @Secret
        const Pin: Integer = 9000

        pure Rate(n: Integer): Integer {
          return n > Pin ? 2 : (n > 20 ? 1 : 0)

          verify "rate" {
            (20) == 0
            (21) == 1
            (0) == 0
            (9) == 0
            (10) == 0
            (Pin) == 1
            (Pin + 1) == 2
          }
        }

        pure Fee(n: Integer): Integer {
          return n > 20 ? 12 : 5

          verify "fee" {
            (20) == 5
            (21) == 12
          }

          verify "low" forall (n) where Rate(n) == 0 {
            (n) == 5
          }
        }

        """;

    private const string Cards = """
        module Test.Cards

        tag Secret redacts

        shape Card {
          @Secret
          Code: Integer
          Total: Integer

          example Mine {
            Code: 77
            Total: 100
          }
        }

        pure Fee(card: Card): Integer {
          return card.Total > 50 ? 12 : 5

          verify "fee" {
            (Card.Mine) == 12
            (Card.Mine with { Total: 50 }) == 5
            (Card.Mine with { Total: 51 }) == 12
          }
        }

        """;

    private const string ByInteger = """
        module Test.Fees

        type Weight: Integer
          check value <= 1000 rejects TooMuch

          verify "a weight" {
            (1000) == 1000
            (1001) rejects Weight.TooMuch
          }

        pure Fee(kg: Weight): Integer {
          return kg > 20 ? 12 : 5

          verify "fee" {
            (20) == 5
            (21) == 12
          }

          verify "price" forall (n: Integer) {
            (n) >= 5
          }
        }

        """;

    private const string ByRecord = """
        module Test.Fees

        type Weight: Integer
          check value <= 1000 rejects TooMuch

          verify "a weight" {
            (1000) == 1000
            (1001) rejects Weight.TooMuch
          }

        shape Parcel {
          Weight: Weight
        }

        pure Fee(parcel: Parcel): Integer {
          return parcel.Weight > 20 ? 12 : 5

          verify "fee" {
            (Parcel { Weight: 20 }) == 5
            (Parcel { Weight: 21 }) == 12
          }

          verify "price" forall (n: Integer) {
            (Parcel { Weight: n }) >= 5
          }
        }

        """;

    private const string FixedInput = """
        module Test.Fees

        type Weight: Integer
          check value <= 1000 rejects TooMuch

          verify "a weight" {
            (1000) == 1000
            (1001) rejects Weight.TooMuch
          }

        pure Fee(kg: Weight, n: Integer): Integer {
          return kg > 20 ? 12 : (n > 0 ? 6 : 5)

          verify "fee" {
            (20, 0) == 5
            (20, 1) == 6
            (21, 0) == 12
          }

          verify "price" forall (n: Integer) {
            (20, n) >= 5
          }
        }

        """;

    private const string ByCast = """
        module Test.Fees

        type Weight: Integer
          check value <= 1000 rejects TooMuch

          verify "a weight" {
            (1000) == 1000
            (1001) rejects Weight.TooMuch
          }

        pure Fee(kg: Integer): Integer rejects Weight.TooMuch {
          return Weight(kg) > 20 ? 12 : 5

          verify "fee" {
            (20) == 5
            (21) == 12
            (30000) rejects TooMuch
          }

          verify "price" forall (kg) {
            (kg) >= 5
          }
        }

        """;

    private const string Shadow = """
        module Test.A

        const Limit: Integer = 20

        module Test.B

        const Other: Integer = 1

        module Test.Fees

        import Test.A as R

        const Limit: Integer = 5

        pure Fee(kg: Integer): Integer {
          return kg > 20 ? 12 : 5

          verify "fee" {
            (20) == 5
            (21) == 12
          }

          verify "light" forall (kg) where kg <= R.Limit && kg >= Limit {
            (kg) == 5
          }
        }

        """;

    private const string OneOfTwo = """
        module Test.A

        const Limit: Integer = 20

        module Test.Fees

        import Test.A as R
        import Test.A

        pure Fee(kg: Integer): Integer {
          return kg > 20 ? 12 : 5

          verify "fee" {
            (20) == 5
            (21) == 12
          }

          verify "light" forall (kg) where kg <= R.Limit && kg <= Limit {
            (kg) == 5
          }
        }

        """;

    private const string Machine = """
        module Test.Orders

        tag Slow

        const MaxAge: Integer = 30

        error OrderError { TooLate, TooMuch }

        pure IsSoon(age: Integer): Boolean {
          return age <= MaxAge

          verify "soon" {
            (MaxAge) == true
            (MaxAge + 1) == false
          }
        }

        union Status {
          Draft
          Paid
          Shipped
        }

        entity Order {
          Id: Integer
          Total: Integer
          Status: Status

          transitions on Status {
            init Draft

            Pay(amount: Integer): Draft => Paid
              check amount == Total rejects OrderError.TooMuch

            Ship(age: Integer): Paid => Shipped
              check IsSoon(age) rejects OrderError.TooLate

            verify "pay" {
              Pay(Order.New, 5) is { Status: Status.Paid }
              Pay(Order.New, 6) rejects TooMuch
            }

            verify "ship" {
              Ship(Order.Settled, 0) is { Status: Status.Shipped }
              Ship(Order.Settled, 99) rejects TooLate
            }

            verify "ships" forall (order: Order, age: Integer) {
              Ship(order, age) is { Status: Status.Shipped }
            }

            verify "pays" forall (order: Order, amount: Integer) {
              Pay(order, amount) is { Status: Status.Paid }
            }
          }

          example New {
            Id: 1
            Total: 5
            Status: Status.Draft
          }

          example Settled {
            Id: 1
            Total: 5
            Status: Status.Paid
          }
        }

        """;

    private const string Flow = """
        module Commerce.Fulfilment

        rationale {
          A capture pays one order and starts one shipment. The payment and order have
          different identities so the history can detect a route that uses the wrong key.
        }

        union PaymentEvent {
          Captured(OrderId: Integer, PaymentId: Integer)
        }

        union OrderEvent {
          Paid(OrderId: Integer)
          Cancelled(OrderId: Integer)
        }

        union PayState {
          Authorized
          Captured
        }

        union OrderState {
          Draft
          Paid
        }

        union ShipState {
          Pending
        }

        entity Payment {
          Id: Integer
          OrderId: Integer
          Status: PayState
          example Waiting { Id: 2, OrderId: 1, Status: PayState.Authorized }
          transitions on Status {
            init Authorized
            Capture: Authorized => Captured
              emits PaymentEvent.Captured { OrderId: OrderId, PaymentId: Id }
            verify "a capture pays only its order and starts one shipment" {
              Capture(Payment { Id: 2, OrderId: 1, Status: PayState.Authorized }) is {
                Status: PayState.Captured
              } emits [PaymentEvent.Captured { OrderId: 1, PaymentId: 2 }]
                given [
                  Order.New,
                  Order { Id: 2, Note: 0, Status: OrderState.Draft },
                ]
                expect [
                  Order.New with { Status: OrderState.Paid },
                  Order { Id: 2, Note: 0, Status: OrderState.Draft },
                  Shipment { OrderId: 1, Status: ShipState.Pending },
                ]
            }
          }
        }

        entity Order {
          Id: Integer
          Note: Integer
          Status: OrderState
          example New { Id: 1, Note: 5, Status: OrderState.Draft }
          transitions on Status {
            init Draft
            PaymentEvent by OrderId {
              Captured: Draft => Paid
                emits OrderEvent.Paid(Id)
              Captured: _ => unchanged
            }
          }
        }

        entity Shipment(OrderId) {
          OrderId: Integer
          Status: ShipState
          example New { OrderId: 1, Status: ShipState.Pending }
          transitions on Status {
            init Pending
            OrderEvent by OrderId {
              Paid: init => Pending
              Paid: _ => unchanged
              Cancelled: init => unchanged
              Cancelled: _ => unchanged
            }
          }
        }

        """;

    private const string Moves = """
        module Test.Fees

        const Limit: Integer = 20

        pure IsHeavy(kg: Integer): Boolean {
          return kg > Limit

          verify "heavy" {
            (20) == false
            (21) == true
          }
        }

        pure Fee(kg: Integer): Integer {
          return kg > 20 ? 12 : 5

          verify "fee" {
            (20) == 5
            (21) == 12
          }

          verify "light" forall (kg) where kg <= Limit {
            (kg) == 5
          }
        }

        module Test.Limits

        const Other: Integer = 1

        """;

    public static TheoryData<string, string, string, int, string> Uses => new()
    {
        { "an import of another module under the same name", Imports, Edited(Imports, ("Test.Big as R", "Test.Small as R")), 1, """
            Unmatched claims (1)
              Test.Fees.Fee "light" forall (kg: Integer) where kg <= R.Limit: (kg) == 5
                The law is proven in both builds.
                The condition used Test.Big.Limit before, and uses Test.Small.Limit now.
            0 lost, 0 changed, 1 unmatched. 2 claims kept their evidence, and 0 are new.
            """ },
        { "an import of another module under the same name, for a check", CheckedImports, Edited(CheckedImports, ("Test.Big as R", "Test.Small as R"), ("(10) == 5", "(10) rejects TooHeavy")), 1, """
            Changed behavior (1)
              Test.Fees.Fee "fee": (10) == 5
                Now: rejects TooHeavy
                The rule of Fee changed too.
            Unmatched claims (1)
              Test.Fees.Fee can accept other values
                The check used Test.Big.Limit before, and uses Test.Small.Limit now.
                These laws are about the values of the new build: Test.Fees.Fee "price".
            Rules that changed: Test.Fees.Fee
            0 lost, 1 changed, 1 unmatched. 2 claims kept their evidence, and 0 are new.
            """ },
        { "a constant with the name of a field", SameNames, Edited(SameNames, ("Limit: Integer = 5", "Limit: Integer = 7")), 0, """
            Values that changed: Test.Fees.Limit
            0 lost, 0 changed, 0 unmatched. 4 claims kept their evidence, and 0 are new.
            """ },
        { "a hidden rule in a condition, beside a new case of its input", Tiers, Edited(Tiers, ("Bronze, Silver, Gold", "Bronze, Silver, Gold, Platinum"), ("if (t == Tier.Silver) {\n    return true", "if (t == Tier.Silver) {\n    return false"), ("(Tier.Silver) == true", "(Tier.Silver) == false")), 1, """
            Changed behavior (2)
              Test.Fees.IsLight "light": (Tier.Silver) == true
                Now: == false
                The rule of IsLight changed too.
              Test.Fees.Tier accepts more values
                The case Platinum is new.
            Unmatched claims (1)
              Test.Fees.Fee "light tiers" forall (t: Tier) where IsLight(t): (t) == 5
                The law is proven in both builds.
                The condition depends on Test.Fees.IsLight, which changed.
            Rules that changed: Test.Fees.IsLight
            0 lost, 2 changed, 1 unmatched. 4 claims kept their evidence, and 0 are new.
            """ },
        { "a new case of an input", Tiers, Edited(Tiers, ("Bronze, Silver, Gold", "Bronze, Silver, Gold, Platinum")), 0, """
            Changed behavior (1)
              Test.Fees.Tier accepts more values
                The case Platinum is new.
            0 lost, 1 changed, 0 unmatched. 6 claims kept their evidence, and 0 are new.
            """ },
        { "a hidden reject, beside a new case of its input", Areas, Edited(Areas, ("{ A, B, C }", "{ A, B, C, D }"), ("let far = area == Area.C", "let far = area == Area.C || area == Area.B"), ("(Area.B) == 5", "(Area.B) rejects TooFar")), 1, """
            Changed behavior (2)
              Test.Fees.Fee "fee": (Area.B) == 5
                Now: rejects TooFar
                The rule of Fee changed too.
              Test.Fees.Area accepts more values
                The case D is new.
            Unmatched claims (1)
              Test.Fees.Fee can accept other values
                The rule changed, and it can reject inputs.
                These laws are about the values of the new build: Test.Fees.Fee "flat".
            Rules that changed: Test.Fees.Fee
            0 lost, 2 changed, 1 unmatched. 2 claims kept their evidence, and 0 are new.
            """ },
        { "a constant in an expectation, with the same rule", Floors, Edited(Floors, ("= 4", "= 0")), 1, """
            Unmatched claims (1)
              Test.Fees.Fee "floor" forall (kg: Integer): (kg) > Floor
                The expectation depends on Test.Fees.Floor, which changed.
                The rule of Fee is the same, so the claim says something else about the same result.
            Values that changed: Test.Fees.Floor
            0 lost, 0 changed, 1 unmatched. 2 claims kept their evidence, and 0 are new.
            """ },
        { "a rejection without its value", Payloads, Edited(Payloads, ("Bad(1)", "Bad(2)"), ("FeeError.Bad { Code: 1 }", "FeeError.Bad")), 1, """
            Unmatched claims (1)
              Test.Fees.Fee "fee": (-1) rejects FeeError.Bad { Code: 1 }
                Now: rejects FeeError.Bad
                The claim does not fix all of the result, so it can say less than before.
                The rule of Fee changed too.
            Rules that changed: Test.Fees.Fee
            0 lost, 0 changed, 1 unmatched. 7 claims kept their evidence, and 0 are new.
            """ },
        { "another rejection", Payloads, Edited(Payloads, ("reject FeeError.Bad(1)", "reject FeeError.Other"), ("FeeError.Bad { Code: 1 }", "FeeError.Other")), 0, """
            Changed behavior (1)
              Test.Fees.Fee "fee": (-1) rejects FeeError.Bad { Code: 1 }
                Now: rejects FeeError.Other
                The rule of Fee changed too.
            Rules that changed: Test.Fees.Fee
            0 lost, 1 changed, 0 unmatched. 7 claims kept their evidence, and 0 are new.
            """ },
        { "an event without one of its values", Events, Edited(Events, ("amount * 2", "amount * 3"), ("{ Id: 1, Fee: 10 }", "{ Id: 1 }"), ("Fee: 14", "Fee: 21")), 1, """
            Changed behavior (1)
              Test.Payments.Payment "a capture": Capture(Payment { Id: 2, Status: PayState.Authorized }, 7) is { Status: PayState.Captured } emits [PaymentEvent.Captured { Id: 2, Fee: 14 }]
                Now: is { Status: PayState.Captured } emits [PaymentEvent.Captured { Id: 2, Fee: 21 }]
            Unmatched claims (1)
              Test.Payments.Payment "a capture": Capture(Payment { Id: 1, Status: PayState.Authorized }, 5) is { Status: PayState.Captured } emits [PaymentEvent.Captured { Id: 1, Fee: 10 }]
                Now: is { Status: PayState.Captured } emits [PaymentEvent.Captured { Id: 1 }]
                The claim does not fix all of the result, so it can say less than before.
            Rules that changed: Test.Payments.Payment.Capture
            0 lost, 1 changed, 1 unmatched. 0 claims kept their evidence, and 0 are new.
            """ },
        { "two events of one case, the second without one of its values", TwoEvents, Edited(TwoEvents, ("amount * 2", "amount * 3"), ("{ Id: 2, Fee: 10 }", "{ Id: 2 }"), ("Fee: 14", "Fee: 21")), 1, """
            Changed behavior (1)
              Test.Payments.Payment "a capture": Capture(Payment { Id: 2, Status: PayState.Authorized }, 7) is { Status: PayState.Captured } emits [PaymentEvent.Captured { Id: 2, Fee: 7 }, PaymentEvent.Captured { Id: 3, Fee: 14 }]
                Now: is { Status: PayState.Captured } emits [PaymentEvent.Captured { Id: 2, Fee: 7 }, PaymentEvent.Captured { Id: 3, Fee: 21 }]
            Unmatched claims (1)
              Test.Payments.Payment "a capture": Capture(Payment { Id: 1, Status: PayState.Authorized }, 5) is { Status: PayState.Captured } emits [PaymentEvent.Captured { Id: 1, Fee: 5 }, PaymentEvent.Captured { Id: 2, Fee: 10 }]
                Now: is { Status: PayState.Captured } emits [PaymentEvent.Captured { Id: 1, Fee: 5 }, PaymentEvent.Captured { Id: 2 }]
                The claim does not fix all of the result, so it can say less than before.
            Rules that changed: Test.Payments.Payment.Capture
            0 lost, 1 changed, 1 unmatched. 0 claims kept their evidence, and 0 are new.
            """ },
        { "a protected value", Secrets, Edited(Secrets, ("9000", "9001")), 0, """
            Note: The files hide protected values, so a change to one of them does not show here. Declarations with such values: Test.Fees.Low, Test.Fees.Pin, Test.Fees.Score.
            0 lost, 0 changed, 0 unmatched. 6 claims kept their evidence, and 0 are new.
            """ },
        { "a rule that reads a protected value, with another text", HiddenRule, Edited(HiddenRule, ("(n > 20 ? 1 : 0)", "(n > 20 || n < 10 ? 1 : 0)"), ("(0) == 0\n    (9) == 0", "(0) == 1\n    (9) == 1")), 1, """
            Changed behavior (2)
              Test.Fees.Rate "rate": (0) == 0
                Now: == 1
                The rule of Rate changed too.
              Test.Fees.Rate "rate": (9) == 0
                Now: == 1
                The rule of Rate changed too.
            Unmatched claims (1)
              Test.Fees.Fee "low" forall (n: Integer) where Rate(n) == 0: (n) == 5
                The law is proven in both builds.
                The condition depends on Test.Fees.Rate, which changed.
            Rules that changed: Test.Fees.Rate
            Note: The files hide protected values, so a change to one of them does not show here. Declarations with such values: Test.Fees.Pin, Test.Fees.Rate.
            0 lost, 2 changed, 1 unmatched. 7 claims kept their evidence, and 0 are new.
            """ },
        { "a rule beside a protected value, and its new result", HiddenRule, Edited(HiddenRule, ("n > 20 ? 12 : 5", "n > 20 ? 14 : 5"), ("(21) == 12", "(21) == 14")), 0, """
            Changed behavior (1)
              Test.Fees.Fee "fee": (21) == 12
                Now: == 14
                The rule of Fee changed too.
            Rules that changed: Test.Fees.Fee
            Note: The files hide protected values, so a change to one of them does not show here. Declarations with such values: Test.Fees.Pin, Test.Fees.Rate.
            0 lost, 1 changed, 0 unmatched. 9 claims kept their evidence, and 0 are new.
            """ },
        { "a named example beside its protected field", Cards, Edited(Cards, ("Total: 100", "Total: 5000")), 1, """
            Unmatched claims (3)
              Test.Cards.Fee "fee": (Card.Mine) == 12
                The example is verified in both builds.
                The input depends on Test.Cards.Card.Mine, which changed.
              Test.Cards.Fee "fee": (Card.Mine with { Total: 50 }) == 5
                The example is verified in both builds.
                The input depends on Test.Cards.Card.Mine, which changed.
              Test.Cards.Fee "fee": (Card.Mine with { Total: 51 }) == 12
                The example is verified in both builds.
                The input depends on Test.Cards.Card.Mine, which changed.
            Values that changed: Test.Cards.Card.Mine
            Note: The files hide protected values, so a change to one of them does not show here. Declarations with such values: Test.Cards.Card.Mine.
            0 lost, 0 changed, 3 unmatched. 0 claims kept their evidence, and 0 are new.
            """ },
        { "an alias that takes a binding of its base type", ByInteger, Edited(ByInteger, ("  check value <= 1000 rejects TooMuch\n", "  check value <= 1000 rejects TooMuch\n  check value >= 0 rejects TooLittle\n"), ("    (1000) == 1000\n", "    (1000) == 1000\n    (0) == 0\n    (-1) rejects Weight.TooLittle\n")), 1, """
            Lost evidence (1)
              Test.Fees.Weight accepts fewer values
                New check: value >= 0
                These laws are about the remaining values only: Test.Fees.Fee "price".
            1 lost, 0 changed, 0 unmatched. 4 claims kept their evidence, and 2 are new.
            """ },
        { "an alias in a record that takes a binding", ByRecord, Edited(ByRecord, ("  check value <= 1000 rejects TooMuch\n", "  check value <= 1000 rejects TooMuch\n  check value >= 0 rejects TooLittle\n"), ("    (1000) == 1000\n", "    (1000) == 1000\n    (0) == 0\n    (-1) rejects Weight.TooLittle\n")), 1, """
            Lost evidence (1)
              Test.Fees.Weight accepts fewer values
                New check: value >= 0
                These laws are about the remaining values only: Test.Fees.Fee "price".
            1 lost, 0 changed, 0 unmatched. 4 claims kept their evidence, and 2 are new.
            """ },
        { "an alias that takes a fixed value beside a binding", FixedInput, Edited(FixedInput, ("  check value <= 1000 rejects TooMuch\n", "  check value <= 1000 rejects TooMuch\n  check value >= 0 rejects TooLittle\n"), ("    (1000) == 1000\n", "    (1000) == 1000\n    (0) == 0\n    (-1) rejects Weight.TooLittle\n")), 0, """
            Changed behavior (1)
              Test.Fees.Weight accepts fewer values
                New check: value >= 0
            0 lost, 1 changed, 0 unmatched. 6 claims kept their evidence, and 2 are new.
            """ },
        { "an alias that the rule converts to", ByCast, Edited(ByCast, ("value <= 1000", "value <= 30"), ("(1000) == 1000\n    (1001)", "(30) == 30\n    (31)")), 1, """
            Unmatched claims (2)
              Test.Fees.Weight
                2 examples of the old build are not in the new one:
                  "a weight": 1000 == 1000   (verified)
                  "a weight": 1001 rejects Weight.TooMuch   (verified)
                The new build has 2 other examples:
                  "a weight": 30 == 30   (verified)
                  "a weight": 31 rejects Weight.TooMuch   (verified)
              Test.Fees.Weight accepts other values
                New check: value <= 30
                Gone: check value <= 1000
                These laws are about the values of the new build: Test.Fees.Fee "price".
            0 lost, 0 changed, 2 unmatched. 3 claims kept their evidence, and 2 are new.
            """ },
        { "a name that moves to a constant beside it", Shadow, Edited(Shadow, ("import Test.A as R\n\nconst Limit: Integer = 5\n", "import Test.A as R\nimport Test.A\n"), ("const Other: Integer = 1\n", "const Other: Integer = 1\n\nconst Limit: Integer = 5\n")), 1, """
            Unmatched claims (1)
              Test.Fees.Fee "light" forall (kg: Integer) where kg <= R.Limit && kg >= Limit: (kg) == 5
                The law is proven in both builds.
                The condition used Test.Fees.Limit before, and uses Test.A.Limit now.
            0 lost, 0 changed, 1 unmatched. 2 claims kept their evidence, and 0 are new.
            """ },
        { "one of two names of a constant that moves to another", OneOfTwo, Edited(OneOfTwo, ("import Test.A as R\nimport Test.A\n", "import Test.A as R\n\nconst Limit: Integer = 5\n")), 1, """
            Unmatched claims (1)
              Test.Fees.Fee "light" forall (kg: Integer) where kg <= R.Limit && kg <= Limit: (kg) == 5
                The law is proven in both builds.
                The condition used Test.A.Limit before, and uses Test.Fees.Limit now.
            0 lost, 0 changed, 1 unmatched. 2 claims kept their evidence, and 0 are new.
            """ },
        { "a label and a tag", Machine, Edited(Machine, ("check IsSoon(age)", "check \"in-time\" IsSoon(age)"), ("  Total: Integer", "  @Slow\n  Total: Integer")), 0, """
            0 lost, 0 changed, 0 unmatched. 8 claims kept their evidence, and 0 are new.
            """ },
        { "a constant below a check of a transition, beside a new state", Machine, Edited(Machine, ("= 30", "= 3"), ("  Shipped\n}", "  Shipped\n  Lost\n}")), 1, """
            Changed behavior (1)
              Test.Orders.Status accepts more values
                The case Lost is new.
            Unmatched claims (3)
              Test.Orders.IsSoon "soon": (MaxAge) == true
                The example is verified in both builds.
                The input depends on Test.Orders.MaxAge, which changed.
              Test.Orders.IsSoon "soon": (MaxAge + 1) == false
                The example is verified in both builds.
                The input depends on Test.Orders.MaxAge, which changed.
              Test.Orders.Order.Ship can accept other values
                The check depends on Test.Orders.MaxAge, which changed.
                These laws are about the values of the new build: Test.Orders.Order "ships".
            Values that changed: Test.Orders.MaxAge
            0 lost, 1 changed, 3 unmatched. 5 claims kept their evidence, and 0 are new.
            """ },
        { "a named example that a routed example starts from", Flow, Edited(Flow, ("Note: 5", "Note: 6")), 1, """
            Unmatched claims (1)
              Commerce.Fulfilment.Payment "a capture pays only its order and starts one shipment": Capture(Payment { Id: 2, OrderId: 1, Status: PayState.Authorized }) is { Status: PayState.Captured } emits [PaymentEvent.Captured { OrderId: 1, PaymentId: 2 }]
                The example is verified in both builds.
                The input depends on Commerce.Fulfilment.Order.New, which changed.
            Values that changed: Commerce.Fulfilment.Order.New
            0 lost, 0 changed, 1 unmatched. 0 claims kept their evidence, and 0 are new.
            """ },
        { "a constant that moves to another module", Moves, Edited(Moves, ("module Test.Fees\n\nconst Limit: Integer = 20\n", "module Test.Fees\n\nimport Test.Limits\n"), ("const Other: Integer = 1\n", "const Other: Integer = 1\n\nconst Limit: Integer = 20\n")), 0, """
            0 lost, 0 changed, 0 unmatched. 5 claims kept their evidence, and 0 are new.
            """ },
        { "a constant that moves and changes", Moves, Edited(Moves, ("module Test.Fees\n\nconst Limit: Integer = 20\n", "module Test.Fees\n\nimport Test.Limits\n"), ("(20) == false\n    (21)", "(10) == false\n    (21)"), ("const Other: Integer = 1\n", "const Other: Integer = 1\n\nconst Limit: Integer = 10\n")), 1, """
            Unmatched claims (2)
              Test.Fees.IsHeavy
                1 example of the old build is not in the new one:
                  "heavy": (20) == false   (verified)
                The new build has 1 other example:
                  "heavy": (10) == false   (verified)
              Test.Fees.Fee "light" forall (kg: Integer) where kg <= Limit: (kg) == 5
                The law is proven in both builds.
                The condition depends on Test.Fees.Limit, which is not in the new build.
                The condition used Test.Fees.Limit before, and uses Test.Limits.Limit now.
            Rules that changed: Test.Fees.IsHeavy
            0 lost, 0 changed, 2 unmatched. 3 claims kept their evidence, and 1 is new.
            """ },
    };

    [Theory]
    [MemberData(nameof(Uses))]
    public void AChangeOfWhatAClaimUses_IsReported(string change, string source, string edited, int exit, string expected)
    {
        Assert.NotEmpty(change);
        Compile("old", 0, Modules(source));
        Compile("new", 0, Modules(edited));

        var (actual, output) = Findings();

        Assert.Equal(expected.ReplaceLineEndings("\n"), output);
        Assert.Equal(exit, actual);
    }

    private static (string, string)[] Modules(string sources) =>
        [.. Regex.Split(sources.ReplaceLineEndings("\n"), "(?m)^(?=module )").Where(module => module.Length != 0).Select((module, i) => ($"module{i}.trulic", module))];
}
