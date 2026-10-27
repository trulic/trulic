using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The landing gate (#751, R2.2): every landing a function does not carry is
/// a claim Z3 must prove from the facts in scope, or the build fails with
/// TRULIC3020. A guard, an earlier return, an alias-typed parameter, a trait
/// field and a positive divisor are such facts. Z3 names a counterexample
/// where it finds one, and says what it does not read where it cannot
/// decide. A landing whose rejection the clause carries is not owed. There is
/// no sampled fallback: an undecided landing stays refused.
/// </summary>
public class LandingGateTests
{
    // The code is spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string Unproven = "TRULIC3020";

    // One run of the module, shared by the tests: each only reads it. The
    // run stays in this class, so the harness-altitude census sees it.
    private static readonly Lazy<VerifyRun> SharedRun = new(RunModule);

    private readonly VerifyRun _run = SharedRun.Value;

    private static VerifyRun RunModule()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-landing-gate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Gate.trulic"), Module);
            return VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private const string Module = """
        module Gate.Probe

        error MoneyError {
          Negative
        }

        type Money: Decimal
          check value >= 0.0 rejects MoneyError.Negative

        type Quantity: Integer
          check value > 0 rejects OutOfRange("a count is positive")

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        trait Billable {
          Total: Money
        }

        shape Line: Billable {
          Total: Money
        }

        shape Inner {
          Id: WireId
        }

        shape Outer {
          In: Inner
        }

        pure Bare(i: Integer): Integer
          verify "rows" { (1) == 1 }
        {
          let w: WireId = i;
          return w.Value;
        }

        pure Guarded(i: Integer): Integer
          verify "rows" { (1) == 1 }
        {
          if (i >= 0) {
            let w: WireId = i;
            return w.Value;
          }
          return 0;
        }

        pure Earlier(i: Integer): Integer
          verify "rows" { (1) == 1 }
        {
          if (i < 0) {
            return 0;
          }
          let w: WireId = i;
          return w.Value;
        }

        pure FromParam(w: WireId): Integer
          verify "rows" { (1) == 2 }
        {
          let next: WireId = w.Value + 1;
          return next.Value;
        }

        pure Carried(i: Integer): Integer
          rejects WireId.OutOfRange
          verify "rows" {
            (1) == 1
            (-1) rejects WireId.OutOfRange
          }
        {
          let w: WireId = i;
          return w.Value;
        }

        pure Lam(xs: List<Integer>): List<WireId>
          verify "rows" { ([1]) == [1] }
        {
          return xs.map(x => WireId(x));
        }

        pure Filtered(xs: List<Integer>): List<WireId>
          verify "rows" { ([1, -1]) == [1] }
        {
          return xs.filter(x => x >= 0).map(x => WireId(x));
        }

        pure Doubled(item: Billable): Money
          verify "rows" { (Line { Total: 1.00 }) == 2.00 }
        {
          return item.Total.Value * 2.0;
        }

        pure Nested(o: Outer, i: Integer): Outer
          verify "rows" { (Outer { In: Inner { Id: 1 } }, 2) == Outer { In: Inner { Id: 2 } } }
        {
          return o with { In: o.In with { Id: i } };
        }

        pure Fee(zip: String, base: Money): Money
          verify "rows" {
            ("1", 2.00) == 2.00
            ("2", 2.00) == 1.00
          }
        {
          return table (zip) {
            ("1") => base
            (_) => base.Value - 1.00
          };
        }

        pure Split(total: Money, parts: Quantity): Money
          verify "rows" { (4.00, 2) == 2.00 }
        {
          return total / parts;
        }

        pure Tiered(n: Integer): WireId
          verify "rows" {
            (5) == 5
            (-3) == 0
          }
        {
          return table (n) {
            (< 0) => 0
            (_) => n
          };
        }

        pure Magnitude(n: Integer): Integer
          verify "rows" { (-2) == 2 }
        {
          if (n < 0) {
            return 0 - n;
          }
          return n;
        }

        pure AlwaysOut(i: Integer, strict: Boolean): Integer
          rejects WireId.OutOfRange
          verify "rows" {
            (1, false) == 1
            (1, true) rejects WireId.OutOfRange
          }
        {
          if (strict) {
            let w: WireId = -Magnitude(i) - 1;
            return w.Value;
          }
          return i;
        }
        """;

    private Diagnostic UnprovenAt(int line, int column) =>
        Assert.Single(_run.Diagnostics, d => d.Code == Unproven
            && d.Location.Line == line && d.Location.Column == column);

    private VerificationResult LandingAt(string function, int line, int column) =>
        Assert.Single(_run.Results, r => r.Claim == ModuleVcClaim.AliasLanding
            && r.EntryName.StartsWith($"vc.landing.{function}.", StringComparison.Ordinal)
            && r.Line == line && r.Column == column);

    [Fact]
    public void AnUnguardedLanding_FailsWithACounterexample_AndTheRemediesInOrder()
    {
        var error = UnprovenAt(35, 19);

        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Matches(
            @"^`i` may not be a valid WireId: Z3 found it can be -1, which fails `value >= 0` \(WireId\.OutOfRange\)\.$",
            error.Message);
        Assert.Equal(
            "Remedies, in order: 1) take `i` as a `WireId` parameter, so the caller lands it; "
            + "2) guard the landing with `if (i >= 0) { … }`; "
            + "3) handle it with `match WireId(i) { WireId.OutOfRange => …  w => … }`; "
            + "4) declare the rejection: `rejects WireId.OutOfRange`.",
            error.Help);
        Assert.Equal(VerificationState.Failed, LandingAt("Bare", 35, 19).State);
        // The row carries the remedies after the message's first line, so the
        // editor, which reads the row, shows them too.
        Assert.Equal(error.Message + "\n" + error.Help, LandingAt("Bare", 35, 19).Message);
    }

    [Theory]
    [InlineData("Guarded", 43, 21)]
    [InlineData("Earlier", 55, 19)]
    [InlineData("FromParam", 62, 22)]
    [InlineData("Doubled", 92, 10)]
    [InlineData("Split", 116, 10)]
    public void ALandingTheFactsInScopeDecide_Proves(string function, int line, int column)
    {
        // A guard, an earlier return, an alias-typed parameter, a trait's
        // field and a positive divisor each state the fact Z3 needs.
        Assert.Equal(VerificationState.Verified, LandingAt(function, line, column).State);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == line);
    }

    [Fact]
    public void ALandingTheClauseCarries_IsNotOwed()
    {
        Assert.DoesNotContain(_run.Results, r => r.Claim == ModuleVcClaim.AliasLanding
            && r.EntryName.StartsWith("vc.landing.Carried.", StringComparison.Ordinal)
            && r.State != VerificationState.Verified);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == 73);
    }

    [Fact]
    public void ALandingInALambda_IsJudgedPerElement()
    {
        var error = UnprovenAt(80, 29);

        // Each input is shrunk toward zero, so the value is the nearest failing one.
        Assert.StartsWith("`x` may not be a valid WireId: Z3 found it can be -1,", error.Message, StringComparison.Ordinal);
        // A lambda cannot raise through the function's clause.
        Assert.DoesNotContain("declare the rejection", error.Help, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatAFilterKeeps_IsNotRead_SoTheLandingIsRefusedWithoutASample()
    {
        var error = UnprovenAt(86, 49);
        var landing = LandingAt("Filtered", 86, 49);

        Assert.Equal(
            "cannot prove that `x` is a valid WireId: Z3 does not read what `xs.filter(x => x >= 0)` holds beyond its element type.",
            error.Message);
        Assert.Equal(VerificationState.Refused, landing.State);
        Assert.Null(landing.SampledCases);
    }

    [Fact]
    public void ALandingInANestedWith_IsOwed()
    {
        Assert.StartsWith("`i` may not be a valid WireId", UnprovenAt(98, 39).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EachLeafOfATable_IsOwed_UnderItsRowAndNoRowAboveIt()
    {
        // The first leaf is a `Money` already. The second is read where its
        // row matches and the row above it does not, so Z3 names a real
        // counterexample, shrunk toward zero.
        Assert.Equal(
            "`base.Value - 1.00` may not be a valid Money: Z3 found that for base = 0 it is -1, "
            + "which fails `value >= 0.0` (MoneyError.Negative).",
            UnprovenAt(109, 12).Message);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == 108);
    }

    [Fact]
    public void ACarriedLandingThatFailsOnEveryPath_IsASureFailure()
    {
        // `-Magnitude(i) - 1` is below zero for every `i`, so the clause's
        // rejection always fires: the landing is a defect, not a rejection.
        var error = Assert.Single(_run.Diagnostics, d => d.Code == "TRULIC2173" && d.Location.Line == 148);
        Assert.Equal(21, error.Location.Column);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(
            "`-Magnitude(i) - 1` is never a valid WireId: it fails `value >= 0` (WireId.OutOfRange) "
            + "wherever the code reaches it. The value fails on every path, so a declared rejection does not make it valid.",
            error.Message);
        Assert.Equal(
            "write `reject WireId.OutOfRange` where the code means to reject, or land a value the checks accept.",
            error.Help);
        Assert.Equal(VerificationState.Failed, LandingAt("AlwaysOut", 148, 21).State);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == 148);
    }

    [Fact]
    public void ASureFailure_ReplaysFromTheProofCache_AsASureFailure()
    {
        // The second run reads the landing's answer from the per-function
        // cache; the error it rebuilds is the same TRULIC2173, help and all.
        var root = Path.Combine(Path.GetTempPath(), "trulic-landing-cache-" + Guid.NewGuid().ToString("N"));
        var sources = Path.Combine(root, "src");
        Directory.CreateDirectory(sources);
        try
        {
            File.WriteAllText(Path.Combine(sources, "Cached.trulic"), """
                module Gate.Cached

                type WireId: Integer
                  check value >= 0 rejects OutOfRange("a wire id is not negative")

                pure Magnitude(n: Integer): Integer
                  verify "rows" { (-2) == 2 }
                {
                  if (n < 0) {
                    return 0 - n;
                  }
                  return n;
                }

                pure AlwaysOut(i: Integer, strict: Boolean): Integer
                  rejects WireId.OutOfRange
                  verify "rows" {
                    (1, false) == 1
                    (1, true) rejects WireId.OutOfRange
                  }
                {
                  if (strict) {
                    let w: WireId = -Magnitude(i) - 1;
                    return w.Value;
                  }
                  return i;
                }
                """);
            var cache = Path.Combine(root, "cache");

            var first = Assert.Single(VerifyRunner.Run(sources, cache).Diagnostics, d => d.Code == "TRULIC2173");
            var replayed = Assert.Single(VerifyRunner.Run(sources, cache).Diagnostics, d => d.Code == "TRULIC2173");

            Assert.Equal(first.Message, replayed.Message);
            Assert.Equal(first.Help, replayed.Help);
            Assert.Equal((first.Location.Line, first.Location.Column), (replayed.Location.Line, replayed.Location.Column));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    [Fact]
    public void ATableLeafTheRowsAboveItGuard_Proves()
    {
        // `n` is reached only where `n < 0` fails, so it is a valid WireId.
        Assert.Equal(VerificationState.Verified, LandingAt("Tiered", 127, 12).State);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == 127);
    }
}
