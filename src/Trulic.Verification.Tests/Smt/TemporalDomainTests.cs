using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The timeline domains the encoder assumes, and the discharge they buy (#796,
/// ADR-0029).
/// <para>
/// The EXPECTED side is recomputed from the host type on every run. The actual
/// side comes from the encoder's table. A hand-written pair of numbers would
/// pin whatever was typed the day it was typed.
/// </para>
/// </summary>
public class TemporalDomainTests : IDisposable
{
    private static readonly long EpochTicks =
        new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    private static readonly int EpochDay = new DateOnly(1970, 1, 1).DayNumber;

    public static TheoryData<string, long, long> Domains() => new()
    {
        // Ticks from the epoch, so the epoch itself is zero.
        { "Instant", DateTime.MinValue.Ticks - EpochTicks, DateTime.MaxValue.Ticks - EpochTicks },
        { "DateTime", DateTime.MinValue.Ticks - EpochTicks, DateTime.MaxValue.Ticks - EpochTicks },
        // Days from the epoch day.
        { "Date", DateOnly.MinValue.DayNumber - EpochDay, DateOnly.MaxValue.DayNumber - EpochDay },
        // Ticks from midnight.
        { "Time", TimeOnly.MinValue.Ticks, TimeOnly.MaxValue.Ticks },
    };

    [Theory]
    [MemberData(nameof(Domains))]
    public void EveryTimelineName_CarriesTheHostRange(string typeName, long min, long max)
    {
        var domain = Trulic.Verification.Smt.SmtTypeMapping.TemporalDomain(typeName);
        Assert.NotNull(domain);
        Assert.Equal((min, max), (domain!.Value.Min, domain.Value.Max));
    }

    /// <summary>
    /// <c>Duration</c> and the two uninterpreted names carry no domain row. A
    /// <c>TimeSpan</c> spans the whole <c>Int64</c> tick range, so its domain IS
    /// the width bound the encoder already asserts.
    /// </summary>
    [Theory]
    [InlineData("Duration")]
    [InlineData("CalendarDuration")]
    [InlineData("Zone")]
    [InlineData("Integer")]
    [InlineData("String")]
    public void EveryOtherName_CarriesNoDomain(string typeName) =>
        Assert.Null(Trulic.Verification.Smt.SmtTypeMapping.TemporalDomain(typeName));

    /// <summary>
    /// The domain is what makes the discharge possible, and this is the
    /// differential that shows it. The same claim over two <c>Integer</c>
    /// parameters refuses on reachable overflow. An <c>Integer</c> spans the
    /// whole <c>Int64</c> range, and their difference does not.
    /// </summary>
    [Fact]
    public void TheDomain_IsWhatTurnsTheOverflowRefusalIntoADischarge()
    {
        var bounded = Run("""
            module Test.Bounded

            pure Between(a: Instant, b: Instant): Duration
              verify "one hour" {
                ("2026-08-01T00:00:00Z", "2026-08-01T01:00:00Z") == "PT1H"
              }
              proof "an ordered pair never gives a negative window" forall (a, b) where a <= b {
                (a, b) >= b - b
              }
            {
              return b - a;
            }
            """);

        var unbounded = Run("""
            module Test.Unbounded

            pure Between(a: Integer, b: Integer): Integer
              verify "one" {
                (1, 2) == 1
              }
              proof "an ordered pair never gives a negative difference" forall (a, b) where a <= b {
                (a, b) >= b - b
              }
            {
              return b - a;
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(bounded, "an_ordered_pair_never_gives_a_negative_window").State);

        var integers = Single(unbounded, "an_ordered_pair_never_gives_a_negative_difference");
        Assert.Equal(VerificationState.Refused, integers.State);
        Assert.Contains("overflow is reachable", integers.Message!, StringComparison.Ordinal);
    }

    /// <summary>
    /// The <c>Date</c> row carries its own weight. A day count is a plain
    /// subtraction and needs no bound. Arithmetic OVER one is tracked. Without
    /// the row Z3 reads the two day numbers as unbounded integers. It then
    /// refuses the product on a reachable overflow.
    /// </summary>
    [Fact]
    public void TheDateDomain_LetsArithmeticOverADayCountDischarge()
    {
        var run = Run("""
            module Test.DoubleDays

            pure DoubleDays(a: Date, b: Date): Integer
              verify "twice the day count" {
                ("2026-01-01", "2026-01-04") == 6
              }
              proof "an ordered pair never counts backwards" forall (a, b) where a <= b {
                (a, b) >= 0
              }
            {
              return a.daysUntil(b) * 2;
            }
            """);

        Assert.Equal(
            VerificationState.Verified,
            Single(run, "an_ordered_pair_never_counts_backwards").State);
    }

    private readonly List<string> _dirs = new();

    private VerifyRun Run(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "trulic-domain-" + Guid.NewGuid().ToString("N"));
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
