using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// A <c>forall</c> claim over a command is answered whatever the command's arrows read off the state (#2087). Each
/// module states true claims, named <c>T …</c>, and false ones, named <c>F …</c>, so a claim that no tier answers
/// fails its test as a wrong answer does.
/// </summary>
public sealed class TransitionClaimTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private const string UnionMachine = """
        module Test
        error StageError {
          Late(Days: Integer)
          Never
        }
        union Notice { Moved(From: Integer, To: Integer) }
        union Stage {
          Held(Days: Integer)
          Lent(Days: Integer)
          Gone
          transitions {
            Lend(by: Integer) {
              [Held(d), Lent { Days: d }] => Lent(d + by) when d > 0
                emits Notice.Moved { From: d, To: d + by }
              Held h => Gone when h.Days == 0
              otherwise rejects StageError.Never
            }
            Drop(limit: Integer): Held { Days: d } => Gone
              check d <= limit rejects StageError.Late(d)
            verify "T first source" forall (n: Integer) where n > 0 && n < 9 {
              Lend(Held(n), 2) == Lent(n + 2)
            }
            verify "F first source" forall (n: Integer) where n > 0 && n < 9 {
              Lend(Held(n), 2) == Lent(n)
            }
            verify "T second source" forall (n: Integer) where n > 0 && n < 9 {
              Lend(Lent(n), 2) == Lent(n + 2) emits [Notice.Moved { From: n, To: n + 2 }]
            }
            verify "F second source" forall (n: Integer) where n > 0 && n < 9 {
              Lend(Lent(n), 2) == Lent(n + 2) emits [Notice.Moved { From: 2, To: n + 2 }]
            }
            verify "T whole state" forall (n: Integer) where n < 1 && n > -1 {
              Lend(Held(n), 2) == Gone
            }
            verify "F whole state" forall (n: Integer) where n < 1 {
              Lend(Held(n), 2) never rejects
            }
            verify "T check" forall (n: Integer, limit: Integer) where n > limit {
              Drop(Held(n), limit) rejects StageError.Late
            }
            verify "F check" forall (n: Integer, limit: Integer) where n >= limit {
              Drop(Held(n), limit) rejects StageError.Late
            }
          }
        }
        """;

    private const string RecordMachine = """
        module Test
        error OrderError { Late }
        shape Slot { Seats: Integer }
        union Stage {
          Held(Days: Integer)
          Placed(Slot: Slot, Spare: Option<Slot>)
          Listed(Days: List<Integer>, Least: Integer)
        }
        shape Order {
          At: Stage
          Total: Integer
          Extra: Option<Slot>
          transitions on At {
            Extend(by: Integer) {
              Held(total) => Held(total + by) when total > 0 && total < 9
                with { Total: total }
              otherwise rejects OrderError.Late
            }
            Take {
              Placed p => Held(p.Spare.Seats) when p.Spare != None && p.Spare.Seats > p.Slot.Seats
              Held(d) => Held(Extra.Seats) when Extra != None && Extra.Seats > d
              Placed { Slot: slot, Spare: _ } => Held(slot.Seats)
              otherwise rejects OrderError.Late
            }
            Longest: Listed { Days: days, Least: d } => Held(days.filter(day => day > d).Length + days.filter(d => d > 1).Length)
            verify "T update" forall (n: Integer, t: Integer) where n > 0 && n < 9 {
              Extend(Order { At: Held(n), Total: t, Extra: None }, 2) is { At: Held(n + 2), Total: n }
            }
            verify "F update" forall (n: Integer, t: Integer) where n > 0 && n < 9 {
              Extend(Order { At: Held(n), Total: t, Extra: None }, 2) is { At: Held(n + 2), Total: t }
            }
            verify "T present value" forall (n: Integer) where n > 1 {
              Take(Order { At: Placed { Slot: Slot { Seats: 1 }, Spare: Some(Slot { Seats: n }) }, Total: 0, Extra: None }) is { At: Held(n) }
            }
            verify "F present value" forall (n: Integer) where n > 1 {
              Take(Order { At: Placed { Slot: Slot { Seats: 1 }, Spare: Some(Slot { Seats: n }) }, Total: 0, Extra: None }) is { At: Held(1) }
            }
            verify "T inner name" forall (n: Integer) where n > 3 {
              Longest(Order { At: Listed { Days: [n, 2], Least: 2 }, Total: 0, Extra: None }) is { At: Held(3) }
            }
            verify "F inner name" forall (n: Integer) where n > 3 {
              Longest(Order { At: Listed { Days: [n, 2], Least: 2 }, Total: 0, Extra: None }) is { At: Held(2) }
            }
            verify "T present field" forall (n: Integer) where n > 1 {
              Take(Order { At: Held(1), Total: 0, Extra: Some(Slot { Seats: n }) }) is { At: Held(n) }
            }
            verify "F present field" forall (n: Integer) where n > 1 {
              Take(Order { At: Held(1), Total: 0, Extra: Some(Slot { Seats: n }) }) is { At: Held(1) }
            }
          }
        }
        """;

    // The shape's parameter `d` and the name `d` of the union's source are two values.
    private const string DecoratedMachine = """
        module Test
        error StageError { Late }
        union Stage {
          Free
          Held(Days: Integer)
          transitions {
            init Free
            Extend(by: Integer): Held(d) => Held(d + by)
              check d < 9 rejects StageError.Late
          }
        }
        shape Order {
          At: Stage
          Total: Integer
          transitions on At {
            Extend(d: Integer)
              check d < 5 rejects StageError.Late
              with { Total: d }
            verify "T update" forall (n: Integer) where n > 5 && n < 9 {
              Extend(Order { At: Held(n), Total: 0 }, 2, 1) == Order { At: Held(n + 2), Total: 1 }
            }
            verify "F update" forall (n: Integer) where n > 5 && n < 9 {
              Extend(Order { At: Held(n), Total: 0 }, 2, 1) == Order { At: Held(n + 2), Total: n }
            }
            verify "F check" forall (n: Integer) where n > 5 && n < 9 {
              Extend(Order { At: Held(n), Total: 0 }, 2, 1) rejects StageError.Late
            }
          }
        }
        """;

    // The two transitions `Go` take the same number of inputs, so the type of the second input selects one.
    private const string OverloadedMachine = """
        module Test
        error StageError { Late }
        union Stage {
          Free
          Held(Days: Integer)
          transitions {
            Go(by: Integer): Held(d) => Held(d + by)
            Go(rate: Decimal): Held(_) => Free
              check rate < 9.5 rejects StageError.Late
            verify "T whole number" forall (n: Integer, by) where n > 0 && n < 9 && by > 0 && by < 9 {
              Go(Held(n), by) == Held(n + by)
            }
            verify "F whole number" forall (n: Integer, by) where n > 0 && n < 9 && by > 0 && by < 9 {
              Go(Held(n), by) == Free
            }
            verify "T decimal" forall (n: Integer, rate) where rate < 9.5 {
              Go(Held(n), rate) == Free
            }
            verify "F decimal" forall (n: Integer, low: Decimal) where low < 9.5 {
              Go(Held(n), low) == Held(n)
            }
            verify "T check" forall (n: Integer, high: Decimal) where high > 9.5 {
              Go(Held(n), high) rejects StageError.Late
            }
            verify "F check" forall (n: Integer, by) where by > 9 {
              Go(Held(n), by) rejects StageError.Late
            }
          }
        }
        shape Order {
          At: Stage
          transitions on At {
            verify "T taken over" forall (n: Integer, by) where n > 0 && n < 9 && by > 0 && by < 9 {
              Go(Order { At: Held(n) }, by) == Order { At: Held(n + by) }
            }
            verify "F taken over" forall (n: Integer, rate) where n > 0 && n < 9 && rate < 9.5 {
              Go(Order { At: Held(n) }, rate) == Order { At: Held(n) }
            }
          }
        }
        """;

    private const string TypeCaseMachine = """
        module Test
        error LoanError { Short }
        shape Hold { Days: Integer }
        shape Lease { Days: Integer }
        union Loan(Hold, Lease) {
          Out(Days: Integer)
          transitions {
            Release {
              Hold h => Out(h.Days) when h.Days > 0
              Lease { Days: d } => Hold { Days: d }
              otherwise rejects LoanError.Short
            }
            Park(h: Hold): Out(_) => h
            verify "T leaves a type case" forall (h: Hold) where h.Days > 0 {
              Release(h) == Out(h.Days)
            }
            verify "F leaves a type case" forall (h: Hold) where h.Days > 0 {
              Release(h) == Out(1)
            }
            verify "T builds a type case" forall (n: Integer) {
              Release(Lease { Days: n }) == Hold { Days: n }
            }
            verify "F builds a type case" forall (n: Integer) {
              Release(Lease { Days: n }) == Lease { Days: n }
            }
            verify "T enters a parameter" forall (h: Hold) {
              Park(Out(1), h) == h
            }
            verify "F enters a parameter" forall (h: Hold) {
              Park(Out(1), h) == Hold { Days: 1 }
            }
          }
        }
        """;

    private const string CapabilityMachine = """
        module Test
        contextual IsPast(at: Instant): Boolean
          using [Moment]
        {
          return at < Moment
          verify "past" {
            (Instant("2026-01-01T00:00:00Z"), Moment: Instant("2026-01-02T00:00:00Z")) == true
          }
        }
        error GateError { Early }
        union Gate {
          Shut
          Open(Since: Instant)
          Count(N: Integer)
          transitions {
            using [Moment]
            init Shut
            Lift: Shut => Open(Moment)
            Close {
              Open(s) => Shut when IsPast(s)
              otherwise rejects GateError.Early
            }
            Bump: Count(n) => Count(n > 5 ? 0 : n)
            verify "T reads none" forall (n: Integer) where n > 5 {
              Bump(Count(n)) == Count(0)
            }
            verify "F reads none" forall (n: Integer) {
              Bump(Count(n)) == Count(n)
            }
            verify "F reads" forall (n: Integer) {
              Lift(Shut) == Count(n)
            }
            verify "F calls" forall (n: Integer) {
              Close(Open(Instant("2026-01-01T00:00:00Z"))) == Count(n)
            }
          }
        }
        """;

    [Theory]
    [InlineData(UnionMachine, 8)]
    [InlineData(RecordMachine, 8)]
    [InlineData(DecoratedMachine, 3)]
    [InlineData(OverloadedMachine, 8)]
    [InlineData(TypeCaseMachine, 6)]
    public void AClaimIsAnswered_WhateverItsCommandReadsOffTheState(string source, int count)
    {
        var claims = Claims(source, out _);

        Assert.Equal(count, claims.Length);
        Assert.All(claims, claim => Assert.Equal(
            (claim.EntryName, IsTrue(claim) ? VerificationState.Verified : VerificationState.Failed),
            (claim.EntryName, claim.State)));
    }

    [Theory]
    [InlineData(UnionMachine)]
    [InlineData(TypeCaseMachine)]
    public void Z3ProvesATrueClaim_AndARunConfirmsIt(string source) =>
        Assert.All(Claims(source, out _).Where(IsTrue), claim =>
        {
            Assert.Null(claim.SampledCases);
            Assert.Equal(CrossCheckKind.Confirmed, claim.CrossCheck?.Kind);
        });

    [Fact]
    public void AClaimThatNoTierAnswers_SaysSo()
    {
        var claims = Claims(CapabilityMachine, out var run);

        Assert.Equal([
            ("forall_Gate_T_reads_none", VerificationState.Verified),
            ("forall_Gate_F_reads_none", VerificationState.Failed),
            ("forall_Gate_F_reads", VerificationState.Refused),
            ("forall_Gate_F_calls", VerificationState.Refused),
        ], claims.Select(claim => (claim.EntryName, claim.State)));
        Assert.Equal([
            (DiagnosticCodes.ForallSamplingRefused, Refusal("F reads", "Lift")),
            (DiagnosticCodes.ForallSamplingRefused, Refusal("F calls", "Close")),
        ], run.Diagnostics.Where(d => d.Message.StartsWith("Forall claim", StringComparison.Ordinal)).Select(d => (d.Code, d.Message)));

        static string Refusal(string claim, string command) =>
            $"Forall claim '{claim}' on `Test.Gate` refused: neither Z3 nor the sampler reads the transition: "
            + $"`{command}` reads the capability `Moment`, for which a claim states no value";
    }

    private static bool IsTrue(VerificationResult claim) => claim.EntryName.Contains("_T_", StringComparison.Ordinal);

    private VerificationResult[] Claims(string source, out VerifyRun run)
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), "{}");
        File.WriteAllText(Path.Combine(_root, "Test.trulic"), source);
        run = VerifyRunner.Run(_root);
        Assert.Empty(run.Analysis!.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message));
        return [.. run.Results.Where(result => result.EntryName.StartsWith("forall_", StringComparison.Ordinal))];
    }
}
