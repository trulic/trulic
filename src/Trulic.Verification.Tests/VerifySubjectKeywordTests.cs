using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// End-to-end execution of the verify-surface grammar (ADR-0012 / ADR-0013):
/// the <c>it</c> subject keyword, the leading-tuple sugar, colon-bound
/// expectations, and named-record variant construction must not only compile
/// but actually discharge — the verify rows run and pass, and the algebraic
/// proofs are Verified.
/// </summary>
public class VerifySubjectKeywordTests : IDisposable
{
    private readonly string _dir;

    public VerifySubjectKeywordTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private VerifyRun Run(string content)
    {
        File.WriteAllText(Path.Combine(_dir, "test.trulic"), content);
        return VerifyRunner.Run(_dir);
    }

    private static string Detail(VerifyRun run) =>
        string.Join("; ", run.Diagnostics.Select(d => $"{d.Code}:{d.Message}")
            .Concat(run.Results.Select(r => $"{r.EntryName}={r.State} {r.Message}")));

    [Fact]
    public void CommutativityProof_WithIt_IsVerified()
    {
        // The `where` bound is the ADR-0009 defect-freedom side-condition, not
        // the claim's: a decimal `+` throws near the top of the `Decimal` range
        // exactly as an integer one throws near the top of its width (#910).
        // The subject of this test is `it`, which reads the same under it.
        var run = Run("""
            module Test.Commute

            pure Sum(a: Decimal, b: Decimal): Decimal
              verify "concrete" {
                it(2.0, 3.0) == 5.0
              }
              verify "addition commutes" forall (a, b) where a >= 0.0 && a <= 1000.0 && b >= 0.0 && b <= 1000.0 {
                it(a, b) == it(b, a)
              }
            {
              return a + b;
            }
            """);

        Assert.False(run.HasFailures, Detail(run));
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void IdempotenceProof_WithNestedIt_IsVerified()
    {
        var run = Run("""
            module Test.Idem

            pure Clamp(x: Integer, lo: Integer, hi: Integer): Integer
              verify "concrete" {
                it(15, 0, 10) == 10
                it(-3, 0, 10) == 0
              }
              verify "clamp is idempotent" forall (x) {
                it(it(x, 0, 10), 0, 10) == it(x, 0, 10)
              }
            {
              return if (x < lo) { lo } else { if (x > hi) { hi } else { x } };
            }
            """);

        Assert.False(run.HasFailures, Detail(run));
        Assert.Equal(3, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void LeadingItAndTupleSugar_VerifyRows_BothPass()
    {
        var run = Run("""
            module Test.Rows

            pure Clamp(x: Integer, lo: Integer, hi: Integer): Integer
              verify "clamps" {
                it(15, 0, 10) == 10
                (5, 0, 10) == 5
                (-3, 0, 10) == 0
              }
            {
              return if (x < lo) { lo } else { if (x > hi) { hi } else { x } };
            }
            """);

        Assert.False(run.HasFailures, Detail(run));
        Assert.Equal(3, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void ColonBoundComparison_Expectation_IsVerified()
    {
        var run = Run("""
            module Test.Colon

            shape Order {
              Total: Decimal
              Items: List<Integer>
            }

            pure Tag(order: Order): Order
              verify "total exceeds floor" {
                (Order { Total: 40.00, Items: [1] }) is { Total: > 30.00 && < 100.00 }
              }
            {
              return order;
            }
            """);

        Assert.False(run.HasFailures, Detail(run));
        var r = Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, r.State);
    }

    [Fact]
    public void NamedRecordConstruction_RoundTrips_ThroughVerify()
    {
        // The named variant is constructed by the function and asserted equal by
        // the verify row — the whole round-trip must compile and pass.
        var run = Run("""
            module Test.Named

            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }

            pure MakeRect(w: Integer, h: Integer): Shape
              verify "builds a rect" {
                it(3, 4) == Shape.Rect { Width: 3, Height: 4 }
              }
            {
              return Shape.Rect { Width: w, Height: h };
            }
            """);

        Assert.False(run.HasFailures, Detail(run));
        var r = Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, r.State);
    }

    [Fact]
    public void BareNameNamedRejection_IsReachable_AndVerifies()
    {
        // A bare (unqualified) named-record rejection exercises the bare-name arm
        // of the rejection-completeness reachability collector and the named
        // construction in a `check … rejects` clause.
        var run = Run("""
            module Test.BareReject

            error VaultError {
              WrongCode(Expected: Integer, Received: Integer)
            }

            pure Open(code: Integer, attempt: Integer): Integer
              rejects VaultError
              check attempt == code rejects WrongCode { Expected: code, Received: attempt }
              verify "wrong code rejects" {
                (10, 20) rejects VaultError.WrongCode
              }
              verify "right code opens" {
                (10, 10) == 10
              }
            {
              return code;
            }
            """);

        Assert.False(run.HasFailures, Detail(run));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void TransitionNamedRejection_Verifies()
    {
        // A transition arrow rejecting via named construction exercises the
        // ConstructExpr arm of the transition error-type inference.
        var run = Run("""
            module Test.TransReject

            union Status {
              Draft
              Open
            }

            error GateError {
              WrongKey(Expected: Integer, Given: Integer)
            }

            entity Vault(Id) {
              Id: Integer
              Status: Status
              Key: Integer

              transitions on Status {
                Unlock(given: Integer) {
                  Draft => Open
                    check given == Key rejects GateError.WrongKey { Expected: Key, Given: given }
                }

                verify "unlock rejects wrong key" {
                  Unlock(Vault { Id: 1, Status: Status.Draft, Key: 7 }, 9)
                    rejects GateError.WrongKey
                }
                verify "unlock opens with right key" {
                  Unlock(Vault { Id: 1, Status: Status.Draft, Key: 7 }, 7)
                    is { Status: Status.Open }
                }
              }
            }
            """);

        Assert.False(run.HasFailures, Detail(run));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void ColonChain_WithDisjunction_And_NestedBlock_Execute()
    {
        var run = Run("""
            module Test.Chain

            shape Line {
              Qty: Integer
              Price: Decimal
            }
            shape Order {
              Total: Decimal
              Head: Line
            }

            pure Tag(order: Order): Order
              verify "chain and nested" {
                (Order { Total: 40.00, Head: Line { Qty: 2, Price: 5.00 } }) is {
                  Total: < 10.00 || > 30.00,
                  Head: { Qty: 2, Price: > 0.00 },
                }
              }
            {
              return order;
            }
            """);

        Assert.False(run.HasFailures, Detail(run));
        var r = Assert.Single(run.Results);
        Assert.Equal(VerificationState.Verified, r.State);
    }

    [Fact]
    public void BareNameNamedConstruction_And_WildcardDestructure_Execute()
    {
        var run = Run("""
            module Test.Bare

            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }

            pure WidthOf(s: Shape): Integer
              verify "bare-name construction and wildcard bind" {
                it(Rect { Width: 7, Height: 9 }) == 7
                (Shape.Dot) == 0
              }
            {
              return match s {
                Rect { Width: w, Height: _ } => w,
                Dot => 0,
              };
            }
            """);

        Assert.False(run.HasFailures, Detail(run));
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void NamedDestructure_WithLiteralAndRelationalFieldPatterns_CompilesAndExecutes()
    {
        // ADR-0013: a named-record match pattern's field value is itself a
        // pattern — a literal (`Width: 1`) or relational (`Width: > 0`), not just
        // a binding. Emitting `var 1` for a literal would be uncompilable C#.
        var run = Run("""
            module Test.PropPattern

            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }

            pure Classify(s: Shape): Integer
              verify "unit square" { it(Shape.Rect { Width: 1, Height: 1 }) == 1 }
              verify "wide" { it(Shape.Rect { Width: 5, Height: 2 }) == 2 }
              verify "dot" { it(Shape.Dot) == 0 }
            {
              return match s {
                Rect { Width: 1, Height: 1 } => 1,
                Rect { Width: > 0, Height: h } => 2,
                Dot => 0,
              };
            }
            """);

        Assert.False(run.HasFailures, Detail(run));
        Assert.Equal(3, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    [Fact]
    public void NamedRecordDestructure_InMatch_Executes()
    {
        // ADR-0013: a >=2-field variant destructures by name in a match arm; the
        // bindings feed the arm body and the whole thing runs.
        var run = Run("""
            module Test.Destructure

            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }

            pure Area(s: Shape): Integer
              verify "rect" {
                (Shape.Rect { Width: 3, Height: 4 }) == 12
              }
              verify "dot" {
                (Shape.Dot) == 0
              }
            {
              return match s {
                Rect { Width: w, Height: h } => w * h,
                Dot => 0,
              };
            }
            """);

        Assert.False(run.HasFailures, Detail(run));
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }
}
