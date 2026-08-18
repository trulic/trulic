using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A <c>forall</c> binding names a PARAMETER, so the parameter's declared type
/// is the one the proof runs over (#796, ADR-0029).
/// <para>
/// The encoder read the binding's WRITTEN type first, and nothing checked that
/// the two agree. So a binding re-spelled its parameter's type for the whole
/// proof, and both directions produced a false <c>Verified</c>. This is the
/// third defect of the same family: the first two dropped the timeline tag at a
/// term BUILDER, and this one takes the wrong type at the SOURCE.
/// </para>
/// <para>
/// The bounds recomputed here come from the host type, never from a number
/// typed into this file.
/// </para>
/// </summary>
public class ForallBindingTypeTests : IDisposable
{
    private static readonly long EpochTicks =
        new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    /// <summary>
    /// The assumption side. An `Integer` parameter carries no host range, and a
    /// binding that calls it an `Instant` must not lend it one. The claim is
    /// false one tick below the `Instant` floor, and that day number is a
    /// perfectly ordinary `Integer` the function returns unchanged.
    /// </summary>
    [Fact]
    public void ABindingThatNamesATimelineType_DoesNotBoundAnIntegerParameter()
    {
        var floor = DateTime.MinValue.Ticks - EpochTicks;
        var run = Run($$"""
            module Test.BindingWidens

            pure Echo(n: Integer): Integer
              verify "echo" {
                (5) == 5
              }
              proof "every integer is at least the instant floor" forall (n: Instant) {
                (n) >= {{floor}}
              }
            {
              return n;
            }
            """);

        var result = Single(run, "every_integer_is_at_least_the_instant_floor");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Contains(
            (floor - 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            result.Message!,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The obligation side, and the more dangerous direction. The function is
    /// byte-for-byte the unbounded shift this tier refuses. Only the binding is
    /// re-spelled, and that read the obligation at the whole `Int64`. A capped
    /// `at` does not cap the WINDOW, so `at + (b - a)` still reaches past
    /// `DateTime.MaxValue`.
    /// <para>
    /// This row is held by the resolver AND by the slot rule in
    /// `ProofRowTypeTests`, so reverting either one alone leaves it green. It
    /// earns its place as the end-to-end statement that this spelling must not
    /// report `Verified`, not as the discriminator for one mechanism.
    /// </para>
    /// </summary>
    [Fact]
    public void ABindingThatNamesInteger_DoesNotWidenAnInstantObligation()
    {
        var ceiling = DateTime.MaxValue.Ticks - EpochTicks;
        var run = Run($$"""
            module Test.BindingNarrows

            pure Shift(at: Instant, a: Instant, b: Instant): Instant
              verify "a zero window leaves the instant alone" {
                ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
              }
              proof "a forward window never moves the instant back" forall (at: Integer, a: Instant, b: Instant) where ((a <= b) && ((at >= 0) && (at <= {{ceiling}}))) {
                (at, a, b) >= at
              }
            {
              return at + (b - a);
            }
            """);

        Assert.Equal(
            VerificationState.Refused,
            Single(run, "a_forward_window_never_moves_the_instant_back").State);
    }

    /// <summary>
    /// The same seam carries a refined alias's `check`. An `Integer` parameter
    /// satisfies no `check`, and a binding that names the alias must not assume
    /// one. This half predates the timeline work, and the same fix closes it.
    /// </summary>
    [Fact]
    public void ABindingThatNamesARefinedAlias_DoesNotAssumeItsCheck()
    {
        var run = Run("""
            module Test.BindingRefines

            type Positive: Integer
              check value > 0 rejects NotPositive("must be positive")

            pure Echo(n: Integer): Integer
              verify "echo" {
                (5) == 5
              }
              proof "every integer is positive" forall (n: Positive) {
                (n) > 0
              }
            {
              return n;
            }
            """);

        var result = Single(run, "every_integer_is_positive");
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Contains("n = 0", result.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The silence half. A binding that AGREES with its parameter is the
    /// ordinary spelling, and it must keep discharging. Without this row a fix
    /// that ignored every written binding type would look correct.
    /// </summary>
    [Fact]
    public void ABindingThatAgreesWithItsParameter_StillDischarges()
    {
        var run = Run("""
            module Test.BindingAgrees

            pure Span(a: Date, b: Date): Integer
              verify "one day apart" {
                ("2026-01-01", "2026-01-02") == 1
              }
              proof "an ordered pair never counts backwards" forall (a: Date, b: Date) where a <= b {
                (a, b) >= 0
              }
            {
              return a.daysUntil(b);
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "an_ordered_pair_never_counts_backwards").State);
    }

    private readonly List<string> _dirs = new();

    private VerifyRun Run(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-binding-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir, "module.trulic"), source);
        return VerifyRunner.Run(dir);
    }

    private static VerificationResult Single(VerifyRun run, string entryFragment)
    {
        var matches = run.Results
            .Where(r => r.EntryName.Contains(entryFragment, StringComparison.Ordinal))
            .ToList();
        Assert.True(matches.Count == 1,
            $"expected one result whose name carries '{entryFragment}':\n"
            + string.Join("\n", run.Results.Select(r => $"  {r.EntryName} = {r.State} ({r.Message})")));
        return matches[0];
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        GC.SuppressFinalize(this);
    }
}
