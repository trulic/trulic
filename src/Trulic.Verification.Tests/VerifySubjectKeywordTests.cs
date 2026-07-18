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
        var run = Run("""
            module Test.Commute

            pure Sum(a: Integer, b: Integer): Integer
              verify "concrete" {
                it(2, 3) == 5
              }
              proof "addition commutes" forall (a, b) {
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
              }
              proof "clamp is idempotent" forall (x) {
                it(it(x, 0, 10), 0, 10) == it(x, 0, 10)
              }
            {
              return if (x < lo) { lo } else { if (x > hi) { hi } else { x } };
            }
            """);

        Assert.False(run.HasFailures, Detail(run));
        Assert.Equal(2, run.Results.Count);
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
              }
            {
              return if (x < lo) { lo } else { if (x > hi) { hi } else { x } };
            }
            """);

        Assert.False(run.HasFailures, Detail(run));
        Assert.Equal(2, run.Results.Count);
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
