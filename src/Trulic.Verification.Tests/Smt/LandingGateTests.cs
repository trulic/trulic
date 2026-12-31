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
            var run = VerifyRunner.Run(tempDir);
            var blocked = run.Diagnostics.Where(d => d.Code is "TRULIC0001" or "TRULIC2115" or "TRULIC2076").ToArray();
            Assert.True(blocked.Length == 0, string.Join("\n", blocked.Select(d => d.ToString())));
            return run;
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

        type Money: Rational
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
        {
          let w: WireId = i
          return w.Value

          verify "rows" { (1) == 1 }
        }

        pure Guarded(i: Integer): Integer
        {
          if (i >= 0) {
            let w: WireId = i
            return w.Value
          }
          return 0

          verify "rows" { (1) == 1 }
        }

        pure Earlier(i: Integer): Integer
        {
          if (i < 0) {
            return 0
          }
          let w: WireId = i
          return w.Value

          verify "rows" { (1) == 1 }
        }

        pure FromParam(w: SmallWireId): Integer
        {
          let next: WireId = w.Value + 1
          return next.Value

          verify "rows" { (1) == 2 }
        }

        pure Carried(i: Integer): Integer
          rejects WireId.OutOfRange
        {
          let w: WireId = i
          return w.Value

          verify "rows" {
            (1) == 1
            (-1) rejects WireId.OutOfRange
          }
        }

        pure Lam(xs: List<Integer>): List<WireId>
        {
          return xs.map(x => WireId(x))

          verify "rows" { ([1]) == [1] }
        }

        pure Filtered(xs: List<Integer>): List<WireId>
        {
          return xs.filter(x => x >= 0).map(x => WireId(x))

          verify "rows" { ([1, -1]) == [1] }
        }

        pure Doubled(item: Billable): Money
        {
          return item.Total.Value * 2.0

          verify "rows" { (Line { Total: 1.00 }) == 2.00 }
        }

        pure Nested(o: Outer, i: Integer): Outer
        {
          return o with { In: o.In with { Id: i } }

          verify "rows" { (Outer { In: Inner { Id: 1 } }, 2) == Outer { In: Inner { Id: 2 } } }
        }

        pure Fee(zip: String, base: Money): Money
        {
          return match (zip, zip) {
            ("1", _) => base
            (_, _) => base.Value - 1.00
          }

          verify "rows" {
            ("1", 2.00) == 2.00
            ("2", 2.00) == 1.00
          }
        }

        pure Split(total: Money, parts: Quantity): Money
        {
          return total / parts

          verify "rows" { (4.00, 2) == 2.00 }
        }

        pure Tiered(n: Integer): WireId
        {
          return match (n, n) {
            (< 0, _) => 0
            (_, _) => n
          }

          verify "rows" {
            (5) == 5
            (-3) == 0
          }
        }

        pure Magnitude(n: Integer): Integer
        {
          if (n < 0) {
            return 0 - n
          }
          return n

          verify "rows" { (-2) == 2 }
        }

        pure AlwaysOut(i: Integer, strict: Boolean): Integer
          rejects WireId.OutOfRange
        {
          if (strict) {
            let w: WireId = -Magnitude(i) - 1
            return w.Value
          }
          return i

          verify "rows" {
            (1, false) == 1
            (1, true) rejects WireId.OutOfRange
          }
        }

        type A: Integer
          check value >= 0 rejects ANeg("a is not negative")

        type B: Integer
          check value >= 0 rejects BNeg("b is not negative")

        error E {
          Zero
        }

        type NonZero: Integer
          check value != 0 rejects IsZero("not zero")

        pure ArmGuard(i: Integer, k: Integer): Integer
          rejects A.ANeg
        {
          let x = match k {
            _ when k == 7 => A(i).Value
            _ => 0
          }
          let b: B = i
          return b.Value + x

          verify "rows" {
            (1, 0) == 1
            (5, 7) == 10
            (-1, 7) rejects A.ANeg
          }
        }

        pure EarlierLanding(i: Integer): Integer
          rejects A.ANeg
        {
          let a: A = i
          let b: B = i
          return a.Value + b.Value

          verify "rows" {
            (1) == 2
            (-1) rejects A.ANeg
          }
        }

        pure UseWire(w: WireId): Integer
        {
          return w.Value

          verify "rows" { (1) == 1 }
        }

        pure Shadowed(n: WireId, o: Option<Integer>): Integer
        {
          return match o {
            Some(n) => UseWire(n)
            None => 0
          }

          verify "rows" {
            (1, Some(2)) == 2
            (1, None) == 0
          }
        }

        pure Twice(i: Integer): Integer
          rejects E
          check i != 0 rejects E.Zero
        {
          return i * 2

          verify "rows" {
            (2) == 4
            (0) rejects E.Zero
          }
        }

        pure UnreadCallee(s: String, i: Integer): Integer
          rejects E
        {
          if (s.startsWith("x")) {
            return Twice(i)
          }
          let n: NonZero = i
          return n.Value

          verify "rows" {
            ("xa", 2) == 4
            ("xa", 0) rejects E.Zero
            ("b", 3) == 3
          }
        }

        pure UnreadLanding(s: String, i: Integer): Integer
          rejects A.ANeg
        {
          if (s.startsWith("x")) {
            let a: A = i
            return a.Value + 1
          }
          let b: B = i
          return b.Value

          verify "rows" {
            ("xa", 1) == 2
            ("xa", -1) rejects A.ANeg
            ("b", 3) == 3
          }
        }

        pure ElseExit(i: Integer): Integer
        {
          if (i < 0) {
            return 0
          } else {
            if (i > 100) {
              return 100
            }
          }
          let w: WireId = i
          return w.Value

          verify "rows" {
            (1) == 1
            (-1) == 0
            (200) == 100
          }
        }

        pure DeadNested(i: Integer): Integer
          rejects WireId.OutOfRange
        {
          let w: WireId = i
          if (i > 5) {
            if (i < 3) {
              let v: WireId = i
              return v.Value
            }
          }
          return w.Value

          verify "rows" {
            (1) == 1
            (-1) rejects WireId.OutOfRange
          }
        }

        pure DeadAfterLanding(i: Integer): Integer
          rejects WireId.OutOfRange
        {
          let w: WireId = i
          if (i < 0) {
            let v: WireId = 0 - i
            return v.Value
          }
          return w.Value

          verify "rows" {
            (1) == 1
            (-1) rejects WireId.OutOfRange
          }
        }

        pure Minus(x: Integer): Integer
        {
          return x - 10

          verify "rows" { (5) == -5 }
        }

        pure CallConstant(b: Boolean): Integer
        {
          if (b) {
            let w: WireId = Minus(5)
            return w.Value
          }
          return 0

          verify "rows" { (false) == 0 }
        }

        pure ArmWrapper(i: Integer): Integer
        {
          let w = WireId(match i { _ => 0 })
          return w.Value

          verify "rows" { (1) == 0 }
        }

        pure GuardedArmLeaf(i: Integer): Integer
        {
          let w = WireId(match i { _ when i >= 0 => i, _ => 0 })
          return w.Value

          verify "rows" { (1) == 1 }
        }

        pure ArmLeafOwed(i: Integer): Integer
        {
          let w = WireId(match i { 1 => 1, _ => i })
          return w.Value

          verify "rows" { (1) == 1 }
        }
        type SmallWireId: Integer
          check value >= 0 && value <= 1000000 rejects OutOfRange("outside increment range")

        pure Big(p: Quantity): Boolean
        {
          return p.Value > 5

          verify "large" { (6) == true }
        }

        pure SafeAnd(n: Integer): Boolean
        {
          return n > 5 && Big(n)

          verify "large" { (6) == true }
        }

        pure UnsafeAnd(n: Integer): Boolean
        {
          return n > -5 && Big(n)

          verify "large" { (6) == true }
        }

        pure UnsafeOr(n: Integer): Boolean
        {
          return n < -5 || Big(n)

          verify "large" { (6) == true }
        }
        """;

    private Diagnostic UnprovenAt(int line, int column) =>
        Assert.Single(_run.Diagnostics, d => d.Code == Unproven
            && d.Location.Line == line && d.Location.Column == column);

    private VerificationResult LandingAt(string function, int line, int column) =>
        Assert.Single(_run.Results, r => r.Claim == ModuleVcClaim.AliasLanding
            && r.EntryName.StartsWith($"vc.landing.{function}.", StringComparison.Ordinal)
            && r.Line == line && r.Column == column);

    [Theory]
    [InlineData("SafeAnd", VerificationState.Verified)]
    [InlineData("UnsafeAnd", VerificationState.Failed)]
    [InlineData("UnsafeOr", VerificationState.Failed)]
    public void ShortCircuitGuardsConstrainTheArgument(string function, VerificationState expected)
    {
        var landing = Assert.Single(_run.Results, r => r.Claim == ModuleVcClaim.AliasLanding
            && r.TargetFunction == $"Gate.Probe.{function}");
        Assert.Equal(expected, landing.State);
        if (expected == VerificationState.Failed)
        {
            Assert.Equal(VerificationFailureReason.ProofDisproven, landing.Reason);
            Assert.Equal("`n` may not be a valid Quantity: Z3 found it can be 0, which fails `value > 0` (Quantity.OutOfRange).",
                landing.Message);
            Assert.Equal(landing.Message, UnprovenAt(landing.Line, landing.Column).Message);
        }
    }

    [Fact]
    public void AnUnguardedLanding_FailsWithACounterexample_AndTheRemediesInOrder()
    {
        var error = UnprovenAt(34, 19);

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
        Assert.Equal(VerificationState.Failed, LandingAt("Bare", 34, 19).State);
        Assert.Equal(error.Message, LandingAt("Bare", 34, 19).Message);
        Assert.Equal(error.Help, LandingAt("Bare", 34, 19).Help);
    }

    [Theory]
    [InlineData("Guarded", 43, 21)]
    [InlineData("Earlier", 56, 19)]
    [InlineData("FromParam", 64, 22)]
    [InlineData("Doubled", 98, 10)]
    [InlineData("Split", 125, 10)]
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
        var error = UnprovenAt(84, 29);

        // Each input is shrunk toward zero, so the value is the nearest failing one.
        Assert.StartsWith("`x` may not be a valid WireId: Z3 found it can be -1,", error.Message, StringComparison.Ordinal);
        // A lambda cannot raise through the function's clause.
        Assert.DoesNotContain("declare the rejection", error.Help, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatAFilterKeeps_IsNotRead_SoTheLandingIsRefusedWithoutASample()
    {
        var error = UnprovenAt(91, 49);
        var landing = LandingAt("Filtered", 91, 49);

        Assert.Equal(
            "cannot prove that `x` is a valid WireId: Z3 does not read what `xs.filter(x => x >= 0)` holds beyond its element type.",
            error.Message);
        Assert.Equal(VerificationState.Refused, landing.State);
        Assert.Null(landing.SampledCases);
    }

    [Fact]
    public void ALandingInANestedWith_IsOwed()
    {
        Assert.StartsWith("`i` may not be a valid WireId", UnprovenAt(105, 39).Message, StringComparison.Ordinal);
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
            UnprovenAt(114, 15).Message);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == 108);
    }

    [Fact]
    public void ACarriedLandingThatFailsOnEveryPath_IsASureFailure()
    {
        // `-Magnitude(i) - 1` is below zero for every `i`, so the clause's
        // rejection always fires: the landing is a defect, not a rejection.
        var error = Assert.Single(_run.Diagnostics, d => d.Code == "TRULIC2173" && d.Location.Line == 157);
        Assert.Equal(21, error.Location.Column);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(
            "`-Magnitude(i) - 1` is never a valid WireId: it fails `value >= 0` (WireId.OutOfRange) "
            + "wherever the code reaches it. The value fails on every path, so a declared rejection does not make it valid.",
            error.Message);
        Assert.Equal(
            "write `reject WireId.OutOfRange` where the code means to reject, or land a value the checks accept.",
            error.Help);
        Assert.Equal(VerificationState.Failed, LandingAt("AlwaysOut", 157, 21).State);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == 148);
    }

    /// <summary>An error about a landing states no constant that a tag protects: not the constant, not a value computed from
    /// it, and not a check that passes it on, in this module or in the one that declares the type. A tag that arrives after
    /// the claim was cached counts.</summary>
    [Fact]
    public void AProtectedConstant_StaysOutOfTheErrorAndTheProofCache()
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-landing-secret-" + Guid.NewGuid().ToString("N"));
        var sources = Path.Combine(root, "src");
        var cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(sources);
        try
        {
            string[] Errors(string tag)
            {
                File.WriteAllText(Path.Combine(sources, "Limits.trulic"), $$"""
                    module Gate.Limits

                    tag Secret redacts

                    pure Above(n: Integer, limit: {{tag}}Integer): Boolean {
                      return n > limit

                      verify "above" { (2, 1) == true }
                    }

                    type Big: Integer
                      check Above(value, 7000001) rejects Small
                    """);
                File.WriteAllText(Path.Combine(sources, "Cards.trulic"), $$"""
                    module Gate.Cards

                    import Gate.Limits { Big, Secret }

                    type Pin: Integer
                      check value > 0 rejects Bad

                    shape Card {
                      {{tag}}Code: Integer
                      Number: Pin
                    }

                    shape Tall {
                      Height: Integer

                      check Over(Height, 7000002) rejects Short

                      transitions {
                        init { Height: 7000003 }

                        Set(to: Integer): _ => with { Height: to }

                        verify "set" { Set(Tall { Height: 7000004 }, 7000005) is { Height: 7000005 } }
                      }
                    }

                    pure Over(n: Integer, limit: {{tag}}Integer): Boolean {
                      return n > limit

                      verify "over" { (2, 1) == true }
                    }

                    pure Less(n: Integer): Integer {
                      return n - 1

                      verify "less" { (1) == 0 }
                    }

                    pure Grow(n: Integer): Big {
                      return n

                      verify "grow" { (7000006) == 7000006 }
                    }

                    pure Step(): Card {
                      let step = Less(-7000007)
                      return Card { Code: step, Number: step }

                      verify "step" { () is { Number: 1 } }
                    }

                    pure Equal(n: Integer): Pin {
                      return Over(n, -7000009) ? 1 : n

                      verify "equal" { (1) == 1 }
                    }
                    """);
                var run = VerifyRunner.Run(sources, cache);
                Assert.DoesNotContain(run.Diagnostics, d => d.Code is "TRULIC0001" or "TRULIC2115" or "TRULIC2076");
                return [.. run.Diagnostics.Where(d => d.Code == Unproven).Select(d => $"{d.Message} | {d.Help}")];
            }

            Assert.Contains("7000001", string.Join("\n", Errors("")), StringComparison.Ordinal);

            var hidden = Errors("@Secret ");

            Assert.Equal(
                [
                    "`Set`'s `with { Height: to }` may not be a valid Tall: Z3 found a state for which it fails `Over(Height, [redacted])` "
                        + "(Tall.Short). | Remedies, in order: 1) guard the arrow with a `when` under which `Over(Height, [redacted])` holds "
                        + "after the update; 2) check it on the arrow: `check <condition> rejects <Error>.<Member>`, with a member of an "
                        + "error union of yours.",
                    "cannot prove that `n` is a valid Big: Z3 does not read all of it. | Remedies, in order: 1) take `n` as a `Big` "
                        + "parameter, so the caller lands it; 2) guard the landing with `if (Above(n, [redacted])) { … }`; 3) handle it with "
                        + "`match Big(n) { Big.Small => …  w => … }`; 4) declare the rejection: `rejects Big.Small`.",
                    .. new[] { "step", "n" }.Select(value =>
                        $"`{value}` may not be a valid Pin: Z3 found that it can fail `value > 0` (Pin.Bad). | Remedies, in order: 1) take "
                            + $"`{value}` as a `Pin` parameter, so the caller lands it; 2) guard the landing with `if ({value} > 0) {{ … }}`; "
                            + $"3) handle it with `match Pin({value}) {{ Pin.Bad => …  w => … }}`; 4) declare the rejection: `rejects Pin.Bad`."),
                ],
                hidden);
            Assert.Equal(hidden, Errors("@Secret "));
            Assert.All(Directory.EnumerateFiles(cache, "*", SearchOption.AllDirectories),
                file => Assert.DoesNotContain("700000", File.ReadAllText(file), StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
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
                {
                  if (n < 0) {
                    return 0 - n
                  }
                  return n

                  verify "rows" { (-2) == 2 }
                }

                pure AlwaysOut(i: Integer, strict: Boolean): Integer
                  rejects WireId.OutOfRange
                {
                  if (strict) {
                    let w: WireId = -Magnitude(i) - 1
                    return w.Value
                  }
                  return i

                  verify "rows" {
                    (1, false) == 1
                    (1, true) rejects WireId.OutOfRange
                  }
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

    /// <summary>A guard restates a landing only where their lambdas are the same expression; two block bodies are
    /// never taken as the same, so the landing stays owed (#1670).</summary>
    [Fact]
    public void AGuardWithAnotherBlockLambda_DoesNotRestateTheLanding()
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-landing-block-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "Blocks.trulic"), """
                module Gate.Blocks

                type Positive: Integer
                  check value > 0 rejects Bad("must be positive")

                pure F(xs: List<Integer>): Positive
                {
                  if (xs.sum(x => { return x }) > 0) {
                    return Positive(xs.sum(x => { return 2 - x }))
                  }
                  return Positive(3)

                  verify "v" {
                    ([0]) == 3
                    ([1]) == 1
                  }
                }
                """);

            var error = Assert.Single(VerifyRunner.Run(root).Diagnostics, d => d.Code is Unproven or "TRULIC3021");
            Assert.Equal(
                (Unproven, 9, 21,
                    "cannot prove that `xs.sum(x => { … })` is a valid Positive: Z3 does not read `xs.sum(x => { … })` "
                    + "(member call `sum` is not encoded)."),
                (error.Code, error.Location.Line, error.Location.Column, error.Message));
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
        Assert.Equal(VerificationState.Verified, LandingAt("Tiered", 134, 15).State);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == 127);
    }

    [Fact]
    public void ALandingInAGuardedArm_IsNoFactWhereTheGuardIsFalse()
    {
        // `A(i)` lands only where `k == 7`. Elsewhere `i` may be negative, so
        // the later `B` landing is owed and Z3 finds the counterexample.
        Assert.Equal(VerificationState.Failed, LandingAt("ArmGuard", 188, 14).State);
        Assert.StartsWith("`i` may not be a valid B: Z3 found", UnprovenAt(188, 14).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEarlierLandingOnTheSamePath_IsAFact()
    {
        // The control for the arm: `a: A = i` lands first, on every path, so
        // `i >= 0` holds where `b: B = i` lands.
        Assert.Equal(VerificationState.Verified, LandingAt("EarlierLanding", 202, 14).State);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == 202);
    }

    [Fact]
    public void AnArmBinder_IsItsOwnValue_NotTheParameterItShadows()
    {
        // `Some(n)` binds an Integer that shadows the parameter `n: WireId`.
        // Read as the parameter, the landing proved. It is the arm's own
        // value, and the arm's pattern is spelled as written, never as a
        // placeholder for the node (N-6).
        Assert.Equal(VerificationState.Refused, LandingAt("Shadowed", 221, 24).State);
        var message = UnprovenAt(221, 24).Message;
        Assert.StartsWith(
            "cannot prove that `n` is a valid WireId: Z3 does not read whether `o` matches `Some(n)` (",
            message, StringComparison.Ordinal);
        Assert.DoesNotContain("<", message, StringComparison.Ordinal);
    }

    [Fact]
    public void ABranchOnAnUnreadCondition_LendsNoCalleeCheckToTheCode_AfterIt()
    {
        // `Twice` checks `i != 0` only inside the `if`. After it, nothing says
        // `i != 0`, so the NonZero landing is owed.
        Assert.NotEqual(VerificationState.Verified, LandingAt("UnreadCallee", 249, 20).State);
        UnprovenAt(249, 20);
    }

    [Fact]
    public void ALandingUnderAnUnreadCondition_IsNoFact_AfterTheBranch()
    {
        // `a: A = i` lands only where `s.startsWith("x")`, and that branch
        // returns, so the later `b: B = i` does not have `i >= 0`.
        Assert.NotEqual(VerificationState.Verified, LandingAt("UnreadLanding", 266, 14).State);
        UnprovenAt(266, 14);
    }

    [Fact]
    public void AnIfWhoseThenReturns_GuardsTheRestOfTheBlock_EvenWithAnElse()
    {
        // The `then` returns and the `else` does not, so the code after the
        // `if` runs only where `i < 0` is false.
        Assert.Equal(VerificationState.Verified, LandingAt("ElseExit", 285, 19).State);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == 269);
    }

    [Theory]
    // `i > 5` and `i < 3` cannot both hold.
    [InlineData("DeadNested", 301, 23)]
    // After `w: WireId = i` lands, `i < 0` cannot hold.
    [InlineData("DeadAfterLanding", 318, 21)]
    public void ALandingNoPathReaches_IsNoSureFailure(string function, int line, int column)
    {
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == "TRULIC2173" && d.Location.Line == line);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == line);
        Assert.Equal(VerificationState.Verified, LandingAt(function, line, column).State);
    }

    [Fact]
    public void ACallOverConstants_IsOwedLikeAnyValue()
    {
        // `Minus(5)` is not a literal: the build cannot judge it, no row
        // reaches it, so the gate owes it and Z3 reads the callee.
        Assert.Equal(VerificationState.Failed, LandingAt("CallConstant", 339, 21).State);
        Assert.StartsWith("`Minus(5)` may not be a valid WireId", UnprovenAt(339, 21).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnArmBody_IsALeafOfItsLanding_NotAStatementZ3CannotRead()
    {
        // Probe r1: the arm body is stored as a statement. Read through the
        // shared result flow, the constant `0` is judged valid and nothing is
        // owed; read as the statement, the gate refused it as unreadable.
        Assert.DoesNotContain(_run.Diagnostics, d => (d.Code == Unproven || d.Code == "TRULIC2173")
            && d.Location.Line == 324);
        // A guarded arm's leaf is read under its guard.
        Assert.Equal(VerificationState.Verified, LandingAt("GuardedArmLeaf", 357, 18).State);
        // A leaf no fact decides is owed at the landing, and the message
        // names the leaf as written.
        Assert.StartsWith(
            "`i` may not be a valid WireId: Z3 found it can be -1,",
            UnprovenAt(365, 18).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Name.contains(\"@\")", "\"a@b\"", "Huge(1)", null)]
    [InlineData("Name.contains(\"@\")", "\"a@b\"", "Huge(2)", VerificationFailureReason.DefectFreedomUnproven)]
    [InlineData("Name.contains(\"@\")", "\"a@b\"", "Size(\"x\")", VerificationFailureReason.RefusedOperator)]
    [InlineData("Name.contains(\"@\")", "Named()", "Huge(1)", VerificationFailureReason.RefusedOperator)]
    [InlineData("Name.contains(\"@\") rejects NoAt\n  check Count > 0", "\"a@b\"", "Huge(1)", null)]
    [InlineData("Count > 0 rejects BadCount\n  check Name.contains(\"@\")", "\"a@b\"", "Huge(1)", null)]
    [InlineData("Count > 0", "\"a@b\"", "Huge(1)", null)]
    [InlineData("Count > 0", "\"a@b\"", "Huge(0)", VerificationFailureReason.RefusedOperator)]
    public void AGenericSeed_MustProveFieldsAndOutstandingChecks(
        string check, string name, string count, VerificationFailureReason? failure)
    {
        var root = Path.Combine(Path.GetTempPath(), "trulic-landing-seed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "Slot.trulic"), $$"""
                module Slot
                pure Huge(n: Integer): Integer {
                  return n * 9223372036854775807
                  verify "huge" { (1) == 9223372036854775807 }
                }
                pure Size(s: String): Integer {
                  return s.contains("x") ? 1 : 0
                  verify "size" {
                    ("x") == 1
                    ("a") == 0
                  }
                }
                pure Named(): String {
                  return "a@b"
                  verify "named" { () == "a@b" }
                }
                shape Slot<T> {
                  Held: Option<T>
                  Name: String
                  Count: Integer
                  check {{check}} rejects InvalidSeed
                  transitions {
                    init { Held: None, Name: {{name}}, Count: {{count}} }
                    Keep: _ => unchanged
                    verify "keep" { Keep(Slot<Integer> { Held: None, Name: "a@b", Count: 3 }) is { Count: 3 } }
                  }
                }
                """);
            var run = VerifyRunner.Run(root);
            var seedLine = 23 + check.Count(c => c == '\n');
            var errors = run.Diagnostics.Where(d => d.Location.Line == seedLine).Select(d => (d.Code, d.Location.Column));
            Assert.Equal(failure is null ? [] : new[] { (Unproven, 12) }, errors);
            var proof = Assert.Single(run.Results, r => r.EntryName == "vc.seed.Slot.Slot");
            Assert.Equal(failure is null ? VerificationState.Verified : VerificationState.Unverified, proof.State);
            Assert.Equal(failure, proof.Reason);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void NoGateMessage_CarriesTheFormattersPlaceholder()
    {
        // Every message, remedy and row the gate writes spells its nodes from
        // source (LandingProofGenerator.Describe), never as the expression
        // formatter's placeholder, `<MatchExpr>` or `<ExprStatement>`, across
        // every form this module lands. The pattern is spelled out here, like
        // the code above, so the file states the contract on its own.
        var placeholder = new System.Text.RegularExpressions.Regex(
            "<[A-Z][A-Za-z]*(Expr|Statement|Decl|Block|Arm|Pattern|Clause|Row|Node)>");
        var texts = _run.Diagnostics.SelectMany(d => new[] { d.Message, d.Help ?? "" })
            .Concat(_run.Results.Select(r => r.Message ?? ""));
        Assert.DoesNotContain(texts, placeholder.IsMatch);
    }
}
