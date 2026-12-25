using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Verification.Mutation;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>What the equivalence check says about a variant that changes the order of two decisions or the value of a
/// field update: proved, told apart by an input with its row, or not measured (ADR-0019).</summary>
public sealed class DecisionEquivalenceTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("trulic-decisions-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private const string Errors = """

        error E {
          Low(N: Integer)
          High(N: Integer)
          Shut
        }

        """;

    private MutationRunReport Run(string source)
    {
        var path = Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".trulic");
        File.WriteAllText(path, "module D" + Errors + source);
        var baseline = MutationBaseline.Run([path]);
        Assert.True(baseline.IsOk, baseline.IsError ? baseline.Error.ToString() : "");
        using var runner = new MutationRunner();
        return runner.Run(baseline.Value);
    }

    private string Judged(string source, params MutationOp[] ops) => Judged(Run(source), ops);

    private static string Judged(MutationRunReport report, params MutationOp[] ops) =>
        string.Join('\n', report.Variants.Where(result => ops.Contains(result.Variant.Op)).Select(result =>
            $"{result.Variant.Original}: {result.Outcome}"
            + (result.EquivalenceAssessment is { Verdict: not EquivalenceVerdict.Proved } assessment
                ? $", {assessment.Verdict}{(assessment.Cause is { } cause ? $" ({cause})" : "")} at {assessment.Witness}: {assessment.Row}" : "")));

    [Fact]
    public void Two_arms_that_no_input_shares_are_proved_and_a_shared_input_gives_the_row()
    {
        Assert.Equal("""
            _ when !open; p when p > total: Indistinguishable, Disproved at paid = 1, total = 0, open = false: (1, 0, false) rejects E.Shut
            p when p > total; p when p == total: EquivalentProved
            p when p > total; p when p == total: EquivalentProved
            p when p > total; _ when open: Indistinguishable, Disproved at paid = 1, total = 0, open = true: (1, 0, true) == "over"
            p when p == total; _ when open: DistinguishedByRowFailure
            true when now < from; true when now == from: EquivalentProved
            true when now < from; true when now <= to: DistinguishedByRowFailure
            true when now == from; true when now <= to: DistinguishedByRowFailure
            """, Judged("""
            type Euros: Integer
              check value >= 0 && value <= 1 rejects NotEuros("one euro at most")
              verify "all" {
                (0) == 0
                (1) == 1
                (-1) rejects NotEuros
                (2) rejects NotEuros
              }

            pure Settle(paid: Euros, total: Euros, open: Boolean): String
              rejects E.Shut
            {
              return match paid {
                _ when !open => reject E.Shut
                p when p > total => "over"
                p when p == total => "settled"
                _ => "part"
              }

              verify "all" {
                (1, 0, true) == "over"
                (1, 1, true) == "settled"
                (0, 1, true) == "part"
                (0, 1, false) rejects Shut
              }
            }

            // The first arm shares no input with the second one, and shares one with the third.
            pure Judge(paid: Euros, total: Euros, open: Boolean): String {
              return match paid {
                p when p > total => "over"
                p when p == total => "settled"
                _ when open => "part"
                _ => "late"
              }

              verify "all" {
                (1, 0, false) == "over"
                (1, 1, true) == "settled"
                (0, 1, true) == "part"
                (0, 1, false) == "late"
              }
            }

            contextual Phase(from: Instant, to: Instant): String
              using [Moment]
            {
              let now = Moment
              return match from < to {
                true when now < from => "before"
                true when now == from => "start"
                true when now <= to => "during"
                _ => "after"
              }

              verify "all" {
                ("2026-01-02T00:00:00Z", "2026-01-03T00:00:00Z", Moment: "2026-01-01T00:00:00Z") == "before"
                ("2026-01-02T00:00:00Z", "2026-01-03T00:00:00Z", Moment: "2026-01-02T00:00:00Z") == "start"
                ("2026-01-02T00:00:00Z", "2026-01-03T00:00:00Z", Moment: "2026-01-02T01:00:00Z") == "during"
                ("2026-01-02T00:00:00Z", "2026-01-03T00:00:00Z", Moment: "2026-01-04T00:00:00Z") == "after"
              }
            }
            """, MutationOp.ArmReorder));
    }

    [Fact]
    public void A_moment_that_tells_a_variant_apart_is_named_in_the_row()
    {
        Assert.Equal("""
            >: Indistinguishable, Disproved at on = true, Moment = "2026-02-01T00:00:00Z": (true, Moment: "2026-02-01T00:00:00Z") == false
            >=: Indistinguishable, Disproved at box = Box { Since: At("2026-03-04T00:00:00.123Z"), Until: Some("2026-03-04T00:00:00.123Z") }: (Box { Since: Stamp.At("2026-03-04T00:00:00.123Z"), Until: Some("2026-03-04T00:00:00.123Z") }) == true
            ==: DistinguishedByRowFailure
            """, Judged("""
            contextual Open(on: Boolean): Boolean
              using [Moment]
            {
              return on && Moment > "2026-02-01T00:00:00Z"

              verify "all" {
                (true) == false
                (true, Moment: "2026-03-01T00:00:00Z") == true
                (false, Moment: "2026-03-01T00:00:00Z") == false
              }
            }

            union Stamp {
              Never
              At(Time: Instant)
            }

            shape Box {
              Since: Stamp
              Until: Option<Instant>
            }

            pure Read(box: Box): Boolean {
              return match box.Since {
                Stamp.At(time) => time >= "2026-03-04T00:00:00.123Z" && box.Until == Some(time)
                Stamp.Never => false
              }

              verify "all" {
                (Box { Since: Stamp.Never, Until: None }) == false
                (Box { Since: Stamp.At("2026-03-05T00:00:00Z"), Until: Some("2026-03-05T00:00:00Z") }) == true
                (Box { Since: Stamp.At("2026-03-05T00:00:00Z"), Until: None }) == false
                (Box { Since: Stamp.At("2026-03-03T00:00:00Z"), Until: Some("2026-03-03T00:00:00Z") }) == false
              }
            }
            """, MutationOp.RelationalSwap));
    }

    [Fact]
    public void A_rejection_in_the_body_is_compared_with_its_payload()
    {
        Assert.Equal("""
            k when k < 0; k when k < m: EquivalentProved
            k when k < 0; _ when closed: Indistinguishable, Disproved at n = -1, closed = true: (-1, true) rejects E.Low(-1)
            """, Judged("""
            pure Same(n: Integer, m: Integer): Integer
              rejects E.Low
            {
              return match n {
                k when k < 0 => reject E.Low(k)
                k when k < m => reject E.Low(n)
                _ => 1
              }

              verify "all" {
                (-1, -1) rejects E.Low(-1)
                (1, 5) rejects E.Low(1)
                (5, 5) == 1
              }
            }

            type Step: Integer
              check value >= -1 && value <= 0 rejects NotAStep("one step back at most")
              verify "all" {
                (-1) == -1
                (0) == 0
                (-2) rejects NotAStep
                (1) rejects NotAStep
              }

            pure Other(n: Step, closed: Boolean): Integer
              rejects E.Low
            {
              return match n {
                k when k < 0 => reject E.Low(k)
                _ when closed => reject E.Low(0)
                _ => 1
              }

              verify "all" {
                (-1, false) rejects E.Low(-1)
                (0, true) rejects E.Low(0)
                (0, false) == 1
              }
            }
            """, MutationOp.ArmReorder));
    }

    [Fact]
    public void Checks_that_no_input_fails_together_are_proved_for_a_function_an_alias_and_a_shape()
    {
        Assert.Equal("""
            check from <= to; check to - from <= 90: EquivalentProved
            check to - from <= 90; check from + to <= 1908: Indistinguishable, Disproved at from = 909, to = 1000: (909, 1000) rejects E.High(1000)
            check value >= 0; check value * 3 <= 300: EquivalentProved
            check b > 0; check a / b < 10.0: DistinguishedByAnalysis
            check From <= To; check To - From <= 90: EquivalentProved
            check To - From <= 90; check From + To <= 1908: Indistinguishable, Refused (the order of the checks decides an input) at From = 909, To = 1000: 
            """, Judged("""
            type Day: Integer
              check value >= 0 && value <= 1000 rejects NotADay("a day of the plan")
              verify "all" {
                (0) == 0
                (1000) == 1000
                (-1) rejects NotADay
                (1001) rejects NotADay
              }

            pure Fee(from: Day, to: Day): Integer
              rejects E
              check from <= to rejects E.Low(from)
              check to - from <= 90 rejects E.High(to)
              check from + to <= 1908 rejects E.Shut
            {
              return to - from

              verify "all" {
                (1, 2) == 1
                (3, 2) rejects E.Low(3)
                (3, 200) rejects E.High(200)
                (960, 1000) rejects E.Shut
              }
            }

            type Pct: Decimal
              check value >= 0 rejects Negative("low")
              check value * 3 <= 300 rejects Over("high")
              verify "all" {
                (0.0) == 0.0
                (-1.0) rejects Negative
                (400.0) rejects Over
              }

            error RatioError { Zero, Big }

            // The first check keeps the second one from a division by zero.
            pure Ratio(a: Integer, b: Integer): Boolean
              rejects RatioError
              check b > 0 rejects RatioError.Zero
              check a / b < 10.0 rejects RatioError.Big
            {
              return a > b

              verify "all" {
                (3, 2) == true
                (2, 3) == false
                (1, -1) rejects RatioError.Zero
                (100, 1) rejects RatioError.Big
              }
            }

            shape Range {
              From: Day
              To: Day
              check From <= To rejects E.Low(From)
              check To - From <= 90 rejects E.High(To)
              check From + To <= 1908 rejects E.Shut
            }

            pure Make(from: Day, to: Day): Range
              rejects E
            {
              return Range { From: from, To: to }

              verify "all" {
                (1, 2) == Range { From: 1, To: 2 }
                (3, 2) rejects E.Low(3)
                (3, 200) rejects E.High(200)
                (960, 1000) rejects E.Shut
              }
            }
            """, MutationOp.CheckReorder));
    }

    [Fact]
    public void Checks_that_reject_with_one_kind_differ_only_where_the_payload_does()
    {
        Assert.Equal("""
            check value >= 0; check value != 5 && value != -5: EquivalentProved
            check a > 0; check a > b: EquivalentProved
            check a > b; check b < 4: Indistinguishable, Disproved at a = 1, b = 4: (1, 4) rejects E.Low(1)
            """, Judged("""
            // No row reads the message of a check.
            type Level: Integer
              check value >= 0 rejects NoFloor("below the ground")
              check value != 5 && value != -5 rejects NoFloor("no fifth floor")
              verify "all" {
                (0) == 0
                (-5) rejects NoFloor
                (5) rejects NoFloor
              }

            type Count: Integer
              check value >= 0 && value <= 5 rejects NotACount("a count to five")
              verify "all" {
                (0) == 0
                (5) == 5
                (-1) rejects NotACount
                (6) rejects NotACount
              }

            pure Pay(a: Count, b: Count): Integer
              rejects E.Low
              check a > 0 rejects E.Low(a * 1)
              check a > b rejects E.Low(a)
              check b < 4 rejects E.Low(b)
            {
              return a

              verify "all" {
                (3, 2) == 3
                (0, 0) rejects E.Low(0)
                (2, 3) rejects E.Low(2)
                (5, 4) rejects E.Low(4)
              }
            }
            """, MutationOp.CheckReorder));
    }

    // The state, the guard and the shape's own checks decide which input the checks of an arrow see.
    [Fact]
    public void The_checks_of_an_arrow_change_places_only_for_an_input_that_the_arrow_takes()
    {
        Assert.Equal("""
            check ok; check pay >= Balance: Indistinguishable, Refused (the order of the checks decides an input) at self = { Balance: 1, Limit: 1 }, ok = false, pay = 0: 
            check a; check b: EquivalentProved
            check a; check b: Indistinguishable, Refused (the order of the checks decides an input) at self = Held, a = false, b = false: 
            check From <= 5; check To >= 3: EquivalentProved
            check member; check Balance >= 0: Indistinguishable, Refused (the order of the checks decides an input) at self = { Balance: -1, Since: "2026-01-02" }, force = true, member = false: 
            """, Judged("""
            union State { Closed, Open }

            union Entry {
              Outside
              Inside

              transitions {
                init Outside
                Enter(force: Boolean) {
                  Outside => Inside when force
                  otherwise rejects E.High(0)
                }
                verify "enter" {
                  Enter(Entry.Outside, true) == Entry.Inside
                  Enter(Entry.Outside, false) rejects E.High(0)
                }
              }
            }

            shape Till {
              Status: State
              Balance: Decimal
              Limit: Integer
              check Limit <= 1 && (Balance == 0.0 || Balance == 1.0) rejects E.Shut
              transitions on Status {
                init { Status: State.Closed, Balance: 0.0, Limit: 1 }
                Unlock(ok: Boolean, pay: Integer) {
                  Closed => Open when pay >= 0 && pay < Limit
                    check ok rejects E.Shut
                    check pay >= Balance rejects E.Low(pay)
                  otherwise rejects E.High(pay)
                }
                verify "unlock" {
                  Unlock(Till { Status: State.Closed, Balance: 0.0, Limit: 1 }, true, 0) is { Status: State.Open }
                  Unlock(Till { Status: State.Closed, Balance: 0.0, Limit: 1 }, false, 0) rejects E.Shut
                  Unlock(Till { Status: State.Closed, Balance: 1.0, Limit: 1 }, true, 0) rejects E.Low(0)
                  Unlock(Till { Status: State.Closed, Balance: 0.0, Limit: 1 }, true, 1) rejects E.High(1)
                }
              }
            }

            shape Door {
              Status: State
              transitions on Status {
                init { Status: State.Closed }
                Try(a: Boolean, b: Boolean) {
                  Closed => Open when a || b
                    check a rejects E.Shut
                    check b rejects E.Low(1)
                  otherwise rejects E.High(1)
                }
                verify "try" {
                  Try(Door { Status: State.Closed }, true, true) is { Status: State.Open }
                  Try(Door { Status: State.Closed }, false, true) rejects E.Shut
                  Try(Door { Status: State.Closed }, true, false) rejects E.Low(1)
                  Try(Door { Status: State.Closed }, false, false) rejects E.High(1)
                }
              }
            }

            // The first arrow leaves only the state `Held` where both checks fail.
            union Parcel {
              Draft
              Held
              Sent

              transitions {
                init Draft
                Send(a: Boolean, b: Boolean) {
                  Draft => Held when !a
                  [Draft, Held] => Sent
                    check a rejects E.Shut
                    check b rejects E.Low(1)
                }
                verify "send" {
                  Send(Parcel.Draft, false, true) == Parcel.Held
                  Send(Parcel.Draft, true, true) == Parcel.Sent
                  Send(Parcel.Held, false, true) rejects E.Shut
                  Send(Parcel.Held, true, false) rejects E.Low(1)
                }
              }
            }

            shape Span {
              From: Integer
              To: Integer
              Sent: Boolean
              check From <= To rejects E.Shut
              transitions {
                init { From: 0, To: 5, Sent: false }
                Send: _ => with { Sent: true }
                  check From <= 5 rejects E.High(From)
                  check To >= 3 rejects E.Low(To)
                verify "send" {
                  Send(Span { From: 5, To: 6, Sent: false }) is { Sent: true }
                  Send(Span { From: 6, To: 6, Sent: false }) rejects E.High(6)
                  Send(Span { From: 1, To: 2, Sent: false }) rejects E.Low(2)
                  Send(Span { From: 1, To: 3, Sent: false }) is { Sent: true }
                }
              }
            }

            shape Hall {
              Status: Entry
              Balance: Integer
              Since: Date
              check Balance >= -1 && Since == "2026-01-02" rejects E.Shut
              transitions on Status {
                Enter(member: Boolean)
                  check member rejects E.Shut
                  check Balance >= 0 rejects E.Low(Balance)
                verify "enter" {
                  Enter(Hall { Status: Entry.Outside, Balance: 0, Since: "2026-01-02" }, true, true) is { Status: Entry.Inside }
                  Enter(Hall { Status: Entry.Outside, Balance: 0, Since: "2026-01-02" }, true, false) rejects E.Shut
                  Enter(Hall { Status: Entry.Outside, Balance: -1, Since: "2026-01-02" }, true, true) rejects E.Low(-1)
                }
              }
            }
            """, MutationOp.CheckReorder));
    }

    [Fact]
    public void An_update_of_an_arrow_that_writes_the_value_the_field_holds_is_proved()
    {
        Assert.Equal("""
            Count: 0: EquivalentProved
            Total: Total: EquivalentProved
            Done: true: Indistinguishable, Refused (the interpreter cannot run this subject) at self = Box { Count: 0, Total: 1, Done: false, Since: "2026-03-04T00:00:00.123Z" }: 
            """, Judged("""
            shape Box {
              Count: Integer
              Total: Integer
              Done: Boolean
              Since: Instant
              check Total == 1 && Since == "2026-03-04T00:00:00.123Z" rejects E.Shut
              transitions {
                init { Count: 0, Total: 1, Done: false, Since: "2026-03-04T00:00:00.123Z" }
                Finish: _ => with { Count: 0, Total: Total, Done: true }
                  check Count == 0 rejects E.Low(Count)
                verify "finish" {
                  Finish(Box { Count: 0, Total: 1, Done: true, Since: "2026-03-04T00:00:00.123Z" }) is { Done: true }
                  Finish(Box { Count: 1, Total: 1, Done: false, Since: "2026-03-04T00:00:00.123Z" }) rejects E.Low(1)
                }
              }
            }
            """, MutationOp.UpdateDeletion));
    }

    // `==` reads the identity of an entity, and a row's `is { … }` reads each field.
    [Fact]
    public void An_entity_is_compared_in_each_field_and_not_by_its_identity()
    {
        Assert.Equal("""
            Count: n: Indistinguishable, Disproved at item = Item { Id: 1, Count: 0 }, n = 1: (Item { Id: 1, Count: 0 }, 1) is { Id: 1, Count: 1 }
            Count: n: Indistinguishable, Disproved at item = Item { Id: 1, Count: 0 }, n = 1: (Item { Id: 1, Count: 0 }, 1) is { Piece.Id: 1, Piece.Count: 1, Sent: true }
            Count: item.Count: EquivalentProved
            Count: order.Count: EquivalentProved
            Count: n: Indistinguishable, Disproved at order = Order { Id: 1, Count: 1, Codes: [] }, n = 0: (Order { Id: 1, Count: 1, Codes: [] }, 0) is { Id: 1, Count: 0, Codes: [] }
            check a; check b: Indistinguishable, Disproved at item = Item { Id: 1, Count: 0 }, a = false, b = false: 
            Count: 1: DistinguishedByRowFailure
            Piece: Item { Id: Piece.Id, Count: n }: Indistinguishable, Refused (the interpreter cannot run this subject) at self = Box { Piece: Item { Id: 1, Count: 0 } }, n = 1: 
            Piece: Item { Id: Piece.Id, Count: Piece.Count }: EquivalentProved
            """, Judged("""
            type Key: Integer
              check value == 1 rejects NotAKey("one key")
              verify "all" {
                (1) == 1
                (0) rejects NotAKey
              }

            type Bit: Integer
              check value >= 0 && value <= 1 rejects NotABit("zero or one")
              verify "all" {
                (0) == 0
                (1) == 1
                (-1) rejects NotABit
                (2) rejects NotABit
              }

            entity Item {
              Id: Key
              Count: Bit
            }

            // A list has no equality that the proof tier expands.
            entity Order {
              Id: Key
              Count: Bit
              Codes: List<Bit>
            }

            shape Parcel {
              Piece: Item
              Sent: Boolean
            }

            error F {
              Bad(Piece: Item)
            }

            pure Write(item: Item, n: Bit): Item
              rejects E.Shut
              check item.Count < n rejects E.Shut
            {
              return item with { Count: n }

              verify "all" {
                (Item { Id: 1, Count: 0 }, 1) is { Id: 1 }
                (Item { Id: 1, Count: 1 }, 1) rejects E.Shut
              }
            }

            pure Pack(item: Item, n: Bit): Parcel
              rejects E.Shut
              check item.Count < n rejects E.Shut
            {
              return Parcel { Piece: item with { Count: n }, Sent: true }

              verify "all" {
                (Item { Id: 1, Count: 0 }, 1) is { Sent: true }
                (Item { Id: 1, Count: 1 }, 1) rejects E.Shut
              }
            }

            pure Keep(item: Item): Item {
              return item with { Count: item.Count }

              verify "all" {
                (Item { Id: 1, Count: 0 }) is { Id: 1 }
              }
            }

            pure KeepOrder(order: Order): Order {
              return order with { Count: order.Count }

              verify "all" {
                (Order { Id: 1, Count: 0, Codes: [] }) is { Id: 1 }
              }
            }

            pure WriteOrder(order: Order, n: Bit): Order {
              return order with { Count: n }

              verify "all" {
                (Order { Id: 1, Count: 0, Codes: [] }, 0) is { Id: 1 }
              }
            }

            pure Swap(item: Item, a: Boolean, b: Boolean): Bit
              rejects F
              check item.Count < 1 rejects F.Bad(item)
              check a rejects F.Bad(item)
              check b rejects F.Bad(item with { Count: 1 })
            {
              return item.Count

              verify "all" {
                (Item { Id: 1, Count: 0 }, true, true) == 0
                (Item { Id: 1, Count: 1 }, true, true) rejects F.Bad { Piece.Count: 1 }
                (Item { Id: 1, Count: 0 }, false, true) rejects F.Bad { Piece.Count: 0 }
                (Item { Id: 1, Count: 0 }, true, false) rejects F.Bad { Piece.Count: 1 }
              }
            }

            shape Box {
              Piece: Item
              transitions {
                init { Piece: Item { Id: 1, Count: 0 } }
                Write(n: Bit): _ => with { Piece: Item { Id: Piece.Id, Count: n } }
                  check Piece.Count < n rejects E.Shut
                Keep: _ => with { Piece: Item { Id: Piece.Id, Count: Piece.Count } }
                verify "all" {
                  Write(Box { Piece: Item { Id: 1, Count: 0 } }, 1) is { Piece.Id: 1 }
                  Write(Box { Piece: Item { Id: 1, Count: 1 } }, 1) rejects E.Shut
                  Keep(Box { Piece: Item { Id: 1, Count: 0 } }) is { Piece.Id: 1 }
                }
              }
            }
            """, MutationOp.UpdateDeletion, MutationOp.CheckReorder));
    }

    // Read as the union, `T` has one value: each update of it is harmless, and no input fails `Left == Right`.
    [Fact]
    public void A_type_parameter_is_not_the_declaration_that_has_its_name()
    {
        Assert.Equal("""
            Left: p.Right: Indistinguishable, Disproved at p = Pair { Left: 1, Right: 0, Codes: [] }: (Pair { Left: 1, Right: 0, Codes: [] }) == Pair { Left: 0, Right: 0, Codes: [] }
            """, Judged("""
            type Bit: Integer
              check value >= 0 && value <= 1 rejects NotABit("zero or one")
              verify "all" {
                (0) == 0
                (1) == 1
                (-1) rejects NotABit
                (2) rejects NotABit
              }

            union T { Solo }

            shape Pair<T> {
              Left: T
              Right: T
              Codes: List<Bit>
            }

            error P { Apart, Off }

            shape Equal<T> {
              Left: T
              Right: T
              On: Boolean
              check Left == Right rejects P.Apart
              check On rejects P.Off
            }

            pure Make(right: Bit, on: Boolean): Equal<Bit>
              rejects P
            {
              return Equal<Bit> { Left: 1, Right: right, On: on }

              verify "all" {
                (1, true) is { On: true }
                (0, true) rejects P.Apart
                (1, false) rejects P.Off
              }
            }

            pure Copy(p: Pair<Bit>): Pair<Bit> {
              return p with { Left: p.Right }

              verify "all" {
                (Pair<Bit> { Left: 0, Right: 1, Codes: [] }) is { Right: 1 }
              }
            }
            """, MutationOp.UpdateDeletion, MutationOp.CheckReorder));
    }

    // No proof reads a lambda's arms, and no sampled input takes both of them.
    [Fact]
    public void An_exchange_without_an_input_that_takes_both_is_counted_and_not_measured()
    {
        var report = Run("""
            pure Rank(xs: List<Integer>, m: Integer): List<String> {
              return xs.map(x => match x {
                k when k > m => "big"
                k when k == m => "mid"
                _ => "low"
              })

              verify "all" {
                ([11, 6, 1], 6) == ["big", "mid", "low"]
              }
            }

            pure Pick(xs: List<Integer>, m: Integer): List<String> {
              return xs.map(x => match x {
                k when k > m => "big"
                k when k >= m => "mid"
                _ => "low"
              })

              verify "all" {
                ([11, 6, 1], 6) == ["big", "mid", "low"]
              }
            }

            pure Sign(xs: List<Integer>): List<String> {
              return xs.map(x => match x {
                k when k > 0 => "big"
                _ when x < 0 => "small"
                _ => "mid"
              })

              verify "all" {
                ([1, 0, -1]) == ["big", "mid", "small"]
              }
            }
            """);

        Assert.Equal("""
            k when k > m; k when k >= m: DistinguishedByRowFailure
            """, Judged(report, MutationOp.ArmReorder));
        Assert.Equal(2, report.UnmeasuredExchanges);
    }

    [Fact]
    public void An_update_that_no_row_reads_gets_the_row_that_reads_it()
    {
        Assert.Equal("""
            Name: "x": DistinguishedByRowFailure
            Name: "x": DistinguishedByRowFailure
            Count: 7: Indistinguishable, Disproved at doc = Doc { Name: "", Count: 0, Tags: [], Note: None }, n = 0: (Doc { Name: "", Count: 0, Tags: [], Note: None }, 0) == Doc { Name: "x", Count: 7, Tags: [], Note: Some("y") }
            Count: 7: Indistinguishable, Disproved at doc = Doc { Name: "", Count: 0, Tags: [], Note: None }, n = 0: (Doc { Name: "", Count: 0, Tags: [], Note: None }, 0) == Doc { Name: "x", Count: 7, Tags: [], Note: Some("y") }
            Note: Some("y"): Indistinguishable, Disproved at doc = Doc { Name: "", Count: 0, Tags: [], Note: None }, n = 0: (Doc { Name: "", Count: 0, Tags: [], Note: None }, 0) == Doc { Name: "x", Count: 7, Tags: [], Note: Some("y") }
            """, Judged("""
            shape Doc {
              Name: String
              Count: Integer
              Tags: List<String>
              Note: Option<String>
            }

            pure Edit(doc: Doc, n: Integer): Doc {
              return doc with { Name: "x", Count: 7, Note: Some("y") }

              verify "all" {
                (Doc { Name: "a", Count: 1, Tags: [], Note: None }, 1) is { Name: "x" }
              }
            }
            """, MutationOp.UpdateDeletion, MutationOp.UpdateLiteralStep));
    }
}
