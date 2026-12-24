using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>The variants that change which decision comes first, and the value a field update writes.</summary>
public class MutationDecisionTests
{
    private static readonly MutationOp[] Orders = [MutationOp.ArmReorder, MutationOp.CheckReorder];
    private static readonly MutationOp[] Updates = [MutationOp.UpdateDeletion, MutationOp.UpdateLiteralStep];

    // The lines that each variant writes in place of the original ones.
    private static string Edits(string text, params MutationOp[] ops) =>
        string.Join('\n', MutationVariantGenerator.Generate(SourceModule.Parse(text)).Where(variant => ops.Contains(variant.Op))
            .Select(variant => $"{variant.TargetFqn} {variant.Original} -> {variant.Replacement}: {Changed(text, variant.Edit!.Text)}"));

    private static string Changed(string before, string after)
    {
        var (old, now) = (before.Split('\n'), after.Split('\n'));
        var start = old.Zip(now).TakeWhile(pair => pair.First == pair.Second).Count();
        var end = old.Reverse().Zip(now.Reverse()).TakeWhile(pair => pair.First == pair.Second).Count();
        return string.Join(" | ", now.Take(now.Length - end).Skip(start).Select(line => line.Trim()));
    }

    [Fact]
    public void An_arm_moves_after_each_later_arm_that_can_take_its_input()
    {
        Assert.Equal("""
            Order.Arms.Bands _ > 5; k when k < Limit -> k when k < Limit; _ > 5: 0 => "zero" // second | k when k < Limit => "low"   // third | > 5 => "high", // fourth
            Order.Arms.Covered _ > 5; _ > 7 -> _ > 7; _ > 5: > 7 => "b" | > 5 => "a"
            Order.Arms.Covered _ > 5; k when k > 6 -> k when k > 6; _ > 5: > 7 => "b" | k when k > 6 => "c" | > 5 => "a"
            Order.Arms.Tax ("SE", _); (_, _ > 100.0) -> (_, _ > 100.0); ("SE", _): (_, > 100.0) => 0.1 | ("SE", _) => 0.25
            Order.Arms.Opens k when k == "2026-01-01T00:00:00Z"; k when k == "2026-01-01T00:00:00.0Z" -> k when k == "2026-01-01T00:00:00.0Z"; k when k == "2026-01-01T00:00:00Z": k when k == "2026-01-01T00:00:00.0Z" => 2 | k when k == "2026-01-01T00:00:00Z" => 1
            """, Edits("""
            module Order.Arms

            const Limit: Integer = 10

            error E { Low }

            // The second and the fourth arm share the inputs 6 to 9. The comments keep their places.
            pure Bands(n: Integer): String {
              return match n {
                < 0 => "none" // first
                > 5 => "high" // second
                0 => "zero"   // third
                k when k < Limit => "low", // fourth
                _ => "other"
              }
            }

            // No input takes two arms.
            pure Apart(n: Integer, text: String): String {
              return match (n, text) {
                (< Limit, _) => "a"
                (>= Limit, "x") => "b"
                (>= Limit, "y") => "c"
                (_, _) => "d"
              }
            }

            // An unguarded arm above takes every input that the later arms share.
            pure Covered(n: Integer): String {
              return match n {
                > 5 => "a"
                > 7 => "b"
                k when k > 6 => "c"
                _ => "d"
              }
            }

            // Both arms give one result.
            pure Same(n: Integer, m: Integer): Integer {
              return match n {
                k when k > 5 => 1
                k when m > 5 => 1
                _ => 2
              }
            }

            pure Tax(country: String, total: Decimal): Decimal {
              return match (country, total) {
                ("SE", _) => 0.25
                (_, > 100.0) => 0.1
                (_, _) => 0.0
              }
            }

            // Two texts can be one instant, and never one string.
            pure Opens(at: Instant, name: String): Integer {
              return match at {
                k when k == "2026-01-01T00:00:00Z" => 1
                k when k == "2026-01-01T00:00:00.0Z" => 2
                _ => match name {
                  "a" => 3
                  "b" => 4
                  _ => 5
                }
              }
            }
            """, Orders));
    }

    [Fact]
    public void Two_checks_change_places_where_an_input_can_fail_both()
    {
        Assert.Equal("""
            Order.Checks.Fee check from <= to; check to - from <= 90 -> check to - from <= 90; check from <= to: check to - from <= 90 rejects E.High   // compares two inputs | check from <= to rejects E.Low
            Order.Checks.Fee check to - from <= 90; check days >= 1 -> check days >= 1; check to - from <= 90: check days >= 1 rejects E.Late | check to - from <= 90 rejects E.High
            Order.Checks.Day check value >= 0; check value * 2 <= 60 -> check value * 2 <= 60; check value >= 0: check value * 2 <= 60 rejects E.High | check value >= 0 rejects E.Low
            Order.Checks.Window check From >= 0; check To <= 90 -> check To <= 90; check From >= 0: check To <= 90 rejects E.High | check From >= 0 rejects E.Low
            Order.Checks.Ticket check amount >= 0; check by >= 10 -> check by >= 10; check amount >= 0: check by >= 10 rejects E.Late | check amount >= 0 rejects E.Low
            Order.Checks.Ticket check by >= 10; check by < amount -> check by < amount; check by >= 10: check by < amount rejects E.High | check by >= 10 rejects E.Late
            """, Edits("""
            module Order.Checks

            error E { Low, High, Late }

            pure Fee(from: Integer, to: Integer, days: Integer): Integer
              rejects E
              check from <= to rejects E.Low   // compares two inputs
              check to - from <= 90 rejects E.High
              check days >= 1 rejects E.Late
              check days <= 30 rejects E.High
              check to < 1000 rejects E.High
            {
              return from
            }

            type Day: Integer
              check value >= 0 rejects E.Low
              check value * 2 <= 60 rejects E.High

            shape Window {
              From: Integer
              To: Integer
              check From >= 0 rejects E.Low
              check To <= 90 rejects E.High
            }

            union Status { Open, Closed }

            entity Ticket {
              Id: Uuid
              Status: Status
              Total: Integer

              transitions on Status {
                init Open
                Close(amount: Integer, by: Integer): Open => Closed
                  check amount >= 0 rejects E.Low
                  check by >= 10 rejects E.Late
                  check by < amount rejects E.High
              }
            }
            """, Orders));
    }

    [Fact]
    public void An_update_is_removed_or_writes_the_next_number_or_the_empty_text()
    {
        Assert.Equal("""
            Updates.All.Edit Count: 7 -> (removed): let one = doc
            Updates.All.Edit Count: 7 -> Count: 8: let one = doc with { Count: 8 }
            Updates.All.Edit Name: "x" -> (removed): 
            Updates.All.Edit Name: "x" -> Name: "": Name: "", // the name
            Updates.All.Edit Low: -1.5 -> (removed): 
            Updates.All.Edit Low: -1.5 -> Low: -0.5: Low: -0.5
            Updates.All.Edit Rate: 99999999999999999999999999999999.05 -> (removed): 
            Updates.All.Edit Rate: 99999999999999999999999999999999.05 -> Rate: 100000000000000000000000000000000.05: Rate: 100000000000000000000000000000000.05
            Updates.All.Edit Flags.Hot: true -> (removed): 
            Updates.All.Edit Day: "2026-01-01" -> (removed): Flags.Hot: true
            Updates.All.Ticket Total: 0 -> (removed): with { Note: note }
            Updates.All.Ticket Total: 0 -> Total: 1: with { Total: 1, Note: note }
            Updates.All.Ticket Note: note -> (removed): with { Total: 0 }
            Updates.All.Ticket Note: note -> (removed): 
            Updates.All.Ticket Note: "" -> (removed): 
            Updates.All.Ticket Total: 2 -> (removed): Touch: Closed => unchanged
            Updates.All.Ticket Total: 2 -> Total: 3: Touch: Closed => with { Total: 3 }
            Updates.All.Order Total: amount -> (removed): fulfills("")
            """, Edits("""
            module Updates.All

            shape Flags {
              Hot: Boolean
            }

            shape Doc {
              Name: String
              Count: Integer
              Low: Decimal
              Rate: Rational
              Day: Date
              Flags: Flags
            }

            pure Edit(doc: Doc): Doc {
              let one = doc with { Count: 7 }
              return one with {
                Name: "x", // the name
                Low: -1.5
                Rate: 99999999999999999999999999999999.05
                Flags.Hot: true,
                Day: "2026-01-01"
              }
            }

            union Status { Open, Closed }

            entity Ticket {
              Id: Uuid
              Status: Status
              Total: Integer
              Note: String

              transitions on Status {
                init Open
                Close(note: String): Open => Closed
                  with { Total: 0, Note: note }
                Rename(note: String): Open => unchanged
                  with { Note: note }
                Reopen: Closed => Open
                  with { Note: "" }
                Touch: Closed => with { Total: 2 }
              }
            }

            union Phase {
              Draft
              Held
              Paid

              transitions {
                init Draft
                Pay {
                  Draft => Paid
                  Held => Paid
                }
              }
            }

            shape Order {
              Phase: Phase
              Total: Integer

              transitions on Phase {
                Pay(amount: Integer)
                  with { Total: amount }
              }
            }
            """, Updates));
    }
}
