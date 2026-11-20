using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// What the landing gate (#751) reads at a site and what it says where it
/// cannot read: an unreadable value, an unreadable check, a <c>let</c> whose
/// initializer Z3 does not read, a condition the binder does not record. Where
/// it can read, each guard form (an <c>if</c> side, a match arm with a
/// <c>when</c>, a string pattern, a comparison pattern, a row of a two-column
/// table, the rows above it), a <c>rounded … to N</c> value and an earlier
/// landing with two checks are facts it proves from, and a counterexample is
/// the nearest real one. <see cref="LandingGateTests"/> holds the remedies and
/// the facts in scope; this class holds the readings.
/// </summary>
public class LandingGateReadingTests
{
    // The code is spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string Unproven = "TRULIC3020";

    private static readonly string ReverseRefused =
        "`Reverse` is refused: " + global::Trulic.Verification.Smt.SmtExprEncoder.RefusalReasonFor("Reverse");

    // One run of the module, shared by the tests: each only reads it.
    private static readonly Lazy<VerifyRun> SharedRun = new(() => RunModule(cache: null));

    private readonly VerifyRun _run = SharedRun.Value;

    private static VerifyRun RunModule(string? cache)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-landing-reading-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Reading.trulic"), Module);
            var run = VerifyRunner.Run(tempDir, cache);
            var blocked = run.Diagnostics.Where(d => d.Code == "TRULIC0001" || d.Code.StartsWith("TRULIC2", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error).ToArray();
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
        module Gate.Reading

        type Code: String
          check value.Length == 3 rejects BadCode("three letters")

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        type Cents: Rational
          check value >= 0.0 rejects Negative("not negative")

        type Positive: Rational
          check value > 0.0 rejects NotPositive("positive")

        pure UpperCode(s: String): Code
          verify "rows" { ("abc") == "ABC" }
        {
          return s.toUpper(Locale.Invariant);
        }

        pure UpperCarried(s: String): Code
          rejects Code.BadCode
          verify "rows" {
            ("abc") == "ABC"
            ("ab") rejects Code.BadCode
          }
        {
          return s.toUpper(Locale.Invariant);
        }

        pure CodeOf(s: String): Code
          verify "rows" { ("abc") == "abc" }
        {
          return s;
        }

        pure CodeCarried(s: String): Code
          rejects Code.BadCode
          verify "rows" {
            ("abc") == "abc"
            ("ab") rejects Code.BadCode
          }
        {
          return s;
        }

        pure LetUnread(s: String): Integer
          verify "rows" { ("abc") == 3 }
        {
          let n = s.Reverse.Length;
          let w: WireId = n;
          return w.Value;
        }

        pure AndRight(b: Boolean, i: Integer): Boolean
          verify "rows" { (false, 1) == false }
        {
          return b && WireId(i).Value > 0;
        }

        pure NotBare(i: Integer): Integer
          verify "rows" { (0) == 0 }
        {
          return match i + 1 {
            1 => WireId(i).Value
            _ => 0
          };
        }

        pure FloorPositive(x: Positive): Positive
          verify "rows" { (1.5) == 1.5 }
        {
          return x rounded Floor to 2;
        }

        pure FloorCents(x: Cents): Cents
          verify "rows" { (1.5) == 1.5 }
        {
          return x rounded Floor to 2;
        }

        pure Branches(i: SafeInteger, k: SafeInteger): Integer
          verify "rows" { (1, 1) == 2 }
        {
          if (i >= 0) {
            let a: WireId = i.Value;
            if (k >= 0) {
              let b: WireId = k.Value;
              return a.Value + b.Value;
            }
            return a.Value;
          } else {
            let c: WireId = 0 - i;
            return c.Value;
          }
        }

        pure Arms(k: SafeInteger, i: SafeInteger): Integer
          verify "rows" {
            (0, 1) == 1
            (0, -1) == 1
            (5, 0) == 5
            (-3, 2) == 2
          }
        {
          return match k {
            0 when i >= 0 => WireId(i.Value).Value
            0 => WireId(0 - i).Value
            _ when k > 0 => WireId(k.Value).Value
            _ => WireId(i.Value).Value
          };
        }

        pure Rows(k: SafeInteger, j: SafeInteger): Integer
          verify "rows" {
            (-1, 0) == 1
            (1, 1) == 1
            (200, 0) == 200
            (60, -1) == 59
            (7, 7) == 7
          }
        {
          return table (k, j) {
            (< 0, _) => WireId(0 - k).Value
            (<= 5, >= 0) => WireId(j.Value).Value
            (> 100, _) => WireId(k.Value).Value
            (>= 50, < 0) => WireId(k + j).Value
            (_, _) => WireId(k.Value).Value
          };
        }

        pure Spelled(s: String, i: SafeInteger): Integer
          verify "rows" { ("a", 1) == 3 }
        {
          return match s {
            "a" when i >= 0 => WireId(i.Value).Value + WireId(i + 1).Value
            "b" => WireId(i.Value).Value
            _ => 0
          };
        }

        pure DecimalArms(x: Decimal): Cents
          verify "rows" { (1.5) == 1.5 }
        {
          return match x {
            < 0 => 0.0
            _ => x
          };
        }

        type Small: Integer
          check value <= 10 rejects TooBig("small")

        pure Huge(i: Integer): Integer
          verify "rows" { (1) == 0 }
        {
          if (i > 3000000000) {
            let w: Small = i;
            return w.Value;
          }
          return 0;
        }

        type Pct: Integer
          check value >= 0 rejects Low("a share is not negative")
          check value <= 100 rejects High("a share is at most whole")

        pure Share(i: Integer): Integer
          verify "rows" { (5) == 10 }
        {
          let p: Pct = i;
          let w: WireId = i;
          return p.Value + w.Value;
        }

        pure ShareLowCarried(i: Integer): Integer
          rejects Pct.Low
          verify "rows" {
            (5) == 5
            (-1) rejects Pct.Low
          }
        {
          let p: Pct = i;
          return p.Value;
        }

        pure Nickel(x: Decimal): Cents
          verify "rows" { (1.02) == 1.0 }
        {
          return x rounded HalfUp by 0.05;
        }

        pure Ratio(a: Decimal, b: Decimal): Cents
          verify "rows" {
            (1.0, 2.0) == 0.5
            (1.0, 0.0) == 0.0
          }
        {
          if (b > 0.0 && a >= 0.0) {
            return a / b;
          }
          return 0.0;
        }

        pure Half(n: Integer): Cents
          verify "rows" {
            (3) == 1.5
            (-1) == 0.0
          }
        {
          if (n >= 0) {
            return n / 2;
          }
          return 0.0;
        }

        pure Flagged(i: Integer, s: String): Integer
          verify "rows" {
            (1, "a") == 1
            (-1, "a") == 0
          }
        {
          let ok = i >= 0;
          let t = s;
          if (ok && t == s) {
            let w: WireId = i;
            return w.Value;
          }
          return 0;
        }

        type Tag: String
          check value.startsWith("#") rejects BadTag("a tag starts with #")

        pure TagOf(s: String): Tag
          verify "rows" { ("#a") == "#a" }
        {
          return s;
        }
        type SafeInteger: Integer check value >= -1000000 && value <= 1000000 rejects OutOfRange("outside safe arithmetic")
        """;

    private Diagnostic UnprovenAt(int line, int column) =>
        Assert.Single(_run.Diagnostics, d => d.Code == Unproven
            && d.Location.Line == line && d.Location.Column == column);

    private VerificationResult LandingAt(string function, int line, int column) =>
        Assert.Single(_run.Results, r => r.Claim == ModuleVcClaim.AliasLanding
            && r.EntryName.StartsWith($"vc.landing.{function}.", StringComparison.Ordinal)
            && r.Line == line && r.Column == column);

    private void AssertRefused(string function, int line, int column, string message)
    {
        Assert.Equal(VerificationState.Refused, LandingAt(function, line, column).State);
        Assert.Equal(message, UnprovenAt(line, column).Message);
    }

    [Fact]
    public void AValueZ3DoesNotRead_IsRefused_NamingTheValue()
    {
        AssertRefused("UpperCode", 18, 10,
            "cannot prove that `s.toUpper(Locale.Invariant)` is a valid Code: Z3 does not read "
            + "`s.toUpper(Locale.Invariant)` (`toUpper` is refused: `String` is an uninterpreted sort and no "
            + "case-mapping axioms exist, so the encoder could only relate two mappings when their inputs are "
            + "already equal — which refuses the very merge the member exists for (ADR-0028)).");
    }

    [Fact]
    public void AChecksZ3DoesNotRead_IsRefused_NamingTheAlias()
    {
        AssertRefused("TagOf", 238, 10,
            "cannot prove that `s` is a valid Tag: Z3 does not read the checks of Tag (`startsWith` is refused: "
            + "`startsWith` inspects `String` code points, but `String` encodes as an uninterpreted sort with no "
            + "sequence structure (ADR-0028)).");
    }

    /// <summary>A string's <c>Length</c> is a projection Z3 reads, never
    /// negative (#500), so a check over it is read. The string itself is an
    /// opaque value to Z3, so the message says a value was found without
    /// showing Z3's internal name for it (#1249).</summary>
    [Fact]
    public void AnOpaqueCounterexample_IsNotShown()
    {
        Assert.Equal(VerificationState.Failed, LandingAt("CodeOf", 34, 10).State);
        Assert.Equal(
            "`s` may not be a valid Code: Z3 found a value of it, which fails `value.Length == 3` (Code.BadCode).",
            UnprovenAt(34, 10).Message);
    }

    [Theory]
    [InlineData("UpperCarried", 28)]
    [InlineData("CodeCarried", 44)]
    public void ACarriedLandingZ3CannotRead_OwesNothing(string function, int line)
    {
        // The clause carries the rejection, and Z3 cannot say the landing
        // fails on every path, so there is no sure failure to report.
        Assert.Equal(VerificationState.Verified, LandingAt(function, line, 10).State);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Location.Line == line
            && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void RoundingToAnIncrement_HasAnExactCounterexample()
    {
        var landing = LandingAt("Nickel", 190, 10);
        Assert.Equal(VerificationState.Failed, landing.State);
        Assert.NotNull(landing.Witness);
    }

    [Fact]
    public void ALetZ3DoesNotRead_IsNamedWithItsInitializer()
    {
        AssertRefused("LetUnread", 51, 19,
            $"cannot prove that `n` is a valid WireId: Z3 does not read the value of `n`, `s.Reverse.Length` ({ReverseRefused}).");
    }

    [Theory]
    // The right side of `&&` runs only where `b` holds.
    [InlineData("AndRight", 58, 22)]
    // The subject `i + 1` is no bare name, so the arm's pattern is no guard.
    [InlineData("NotBare", 65, 17)]
    public void AConditionTheBinderDoesNotRecord_IsNamed_NotACounterexample(string function, int line, int column)
    {
        AssertRefused(function, line, column,
            "cannot prove that `i` is a valid WireId: Z3 does not read the condition that leads here.");
    }

    [Fact]
    public void ARoundedValue_IsReadAsTheHostRoundsIt()
    {
        // Floor to two places keeps a non-negative value non-negative, and
        // takes a positive value below one cent to zero.
        Assert.Equal(VerificationState.Verified, LandingAt("FloorCents", 79, 10).State);
        Assert.Equal(VerificationState.Failed, LandingAt("FloorPositive", 73, 10).State);
        Assert.Equal(
            "`x rounded Floor to 2` may not be a valid Positive: Z3 found that for x = 1/101 it is 0, "
            + "which fails `value > 0.0` (Positive.NotPositive).",
            UnprovenAt(73, 10).Message);
    }

    [Theory]
    // Each side of an `if`, and an `if` inside it.
    [InlineData("Branches", 86, 21)]
    [InlineData("Branches", 88, 23)]
    [InlineData("Branches", 93, 21)]
    // A literal pattern with a `when`, the same pattern below it without one,
    // and a wildcard with a `when`.
    [InlineData("Arms", 107, 29)]
    [InlineData("Arms", 108, 17)]
    [InlineData("Arms", 109, 28)]
    // Each comparison pattern, over one and two columns, under the rows above.
    [InlineData("Rows", 124, 24)]
    [InlineData("Rows", 125, 28)]
    [InlineData("Rows", 126, 26)]
    [InlineData("Rows", 128, 22)]
    // A string pattern with a `when`, read twice in one arm.
    [InlineData("Spelled", 136, 31)]
    [InlineData("Spelled", 136, 55)]
    // A comparison of a Decimal subject with a whole number.
    [InlineData("DecimalArms", 147, 10)]
    // An earlier landing with two checks states both.
    [InlineData("Share", 172, 19)]
    // A quotient, Decimal or whole, read where its divisor is positive.
    [InlineData("Ratio", 200, 12)]
    [InlineData("Half", 212, 12)]
    // A guard over `let`s, a Boolean one and a String one, each equal to its
    // initializer.
    [InlineData("Flagged", 226, 21)]
    public void AGuardTheGateReads_Proves(string function, int line, int column)
    {
        Assert.Equal(VerificationState.Verified, LandingAt(function, line, column).State);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven
            && d.Location.Line == line && d.Location.Column == column);
    }

    [Theory]
    // The last arm: `k` is neither 0 nor positive, and nothing bounds `i`.
    [InlineData("Arms", 110, 17, "`i.Value` may not be a valid WireId: Z3 found that for i = -1 it is -1, which fails `value >= 0` (WireId.OutOfRange).")]
    // `k` is in 50..100 and `j` is negative, so the sum can be -1.
    [InlineData("Rows", 127, 28, "`k + j` may not be a valid WireId: Z3 found that for j = -51, k = 50 it is -1, which fails `value >= 0` (WireId.OutOfRange).")]
    // The `"b"` arm has no `when`.
    [InlineData("Spelled", 137, 19, "`i.Value` may not be a valid WireId: Z3 found that for i = -1 it is -1, which fails `value >= 0` (WireId.OutOfRange).")]
    // Both checks are owed; the first one the value fails is named.
    [InlineData("Share", 171, 16, "`i` may not be a valid Pct: Z3 found it can be -1, which fails `value >= 0` (Pct.Low).")]
    // The clause carries `Low`, so only `High` is owed, read where `Low` passed.
    [InlineData("ShareLowCarried", 183, 16, "`i` may not be a valid Pct: Z3 found it can be 101, which fails `value <= 100` (Pct.High).")]
    public void AGuardThatLeavesAFailingValue_GivesTheCounterexample(string function, int line, int column, string message)
    {
        Assert.Equal(VerificationState.Failed, LandingAt(function, line, column).State);
        Assert.Equal(message, UnprovenAt(line, column).Message);
    }

    [Fact]
    public void ACounterexampleNoSmallBoundHolds_IsTheOneZ3Found()
    {
        // Every failing `i` is above 3000000000, past each bound the search
        // shrinks within, so the counterexample is Z3's own, and still real.
        Assert.Equal(VerificationState.Failed, LandingAt("Huge", 158, 20).State);
        var found = Regex.Match(UnprovenAt(158, 20).Message,
            @"^`i` may not be a valid Small: Z3 found it can be (?<value>\d+), which fails `value <= 10` \(Small\.TooBig\)\.$");
        Assert.True(found.Success, UnprovenAt(158, 20).Message);
        Assert.True(long.Parse(found.Groups["value"].Value, System.Globalization.CultureInfo.InvariantCulture) > 3000000000L);
    }

    [Fact]
    public void EveryAnswer_ReplaysFromTheProofCache()
    {
        // The second run reads each landing's answer from the cache: the same
        // rows, and the same errors with their remedies.
        var cache = Path.Combine(Path.GetTempPath(), "trulic-landing-reading-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = RunModule(cache);
            var replayed = RunModule(cache);

            static string Rows(VerifyRun run) => string.Join("\n", run.Results
                .Where(r => r.Claim == ModuleVcClaim.AliasLanding)
                .OrderBy(r => r.EntryName, StringComparer.Ordinal)
                .Select(r => $"{r.EntryName}|{r.State}|{r.Reason}|{r.Line}:{r.Column}|{r.Message}"));
            static string Errors(VerifyRun run) => string.Join("\n", run.Diagnostics
                .Where(d => d.Code == Unproven)
                .OrderBy(d => (d.Location.Line, d.Location.Column))
                .Select(d => $"{d.Location.Line}:{d.Location.Column}|{d.Message}|{d.Help}"));

            Assert.Equal(Rows(first), Rows(replayed));
            Assert.Equal(Errors(first), Errors(replayed));
            Assert.Equal(Rows(_run), Rows(first));
            Assert.Equal(14, first.Diagnostics.Count(d => d.Code == Unproven));
        }
        finally
        {
            try { Directory.Delete(cache, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }
}
