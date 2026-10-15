using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The zone projection and the civil components, taken to execution (#795,
/// ADR-0029).
/// <para>
/// `compile check` passing does not mean the emitted C# compiles, and
/// compiling does not mean it gives the right answer. Every case here runs
/// analysis, feeds the emitted C# to Roslyn, and then EXECUTES it.
/// </para>
/// </summary>
public class ZoneProjectionE2ETests
{
    private const string Fixture = """
        module Test.Zoned

        /// Whether an instant falls in the weekly deletion window.
        pure InDeletionWindow(at: Instant, zone: Zone): Boolean
          verify "Sunday after 02:00 is inside the window" {
            (Instant("2026-03-29T01:00:00Z"), Zone.Of("Europe/Stockholm")) == true
            (Instant("2026-03-29T00:59:59Z"), Zone.Of("Europe/Stockholm")) == false
          }
        {
          let local = at.in(zone);
          return local.Date.DayOfWeek == DayOfWeek.Sunday && local.Time >= Time("02:00:00");
        }

        /// The civil day an instant falls on.
        pure DayNumber(at: Instant, zone: Zone): Integer
          verify "The civil day depends on the zone" {
            (Instant("2026-06-11T23:30:00Z"), Zone.Utc) == 11
            (Instant("2026-06-11T23:30:00Z"), Zone.Of("Europe/Stockholm")) == 12
          }
        {
          return at.in(zone).Date.Day;
        }

        /// The civil hour an instant falls in.
        pure HourOf(at: Instant, zone: Zone): Integer
          verify "Midnight in Stockholm" {
            (Instant("2026-02-11T23:30:00Z"), Zone.Of("Europe/Stockholm")) == 0
          }
        {
          return at.in(zone).Time.Hour;
        }

        /// The last day of the month an instant falls in.
        pure MonthEnd(at: Instant, zone: Zone): Date
          verify "February ends on the 28th in 2026" {
            (Instant("2026-02-11T12:00:00Z"), Zone.Utc) == Date("2026-02-28")
          }
        {
          return at.in(zone).Date.endOfMonth;
        }

        /// How many days the month of an instant has.
        pure MonthLength(at: Instant, zone: Zone): Integer
          verify "February has 28 days in 2026" {
            (Instant("2026-02-11T12:00:00Z"), Zone.Utc) == 28
          }
        {
          return at.in(zone).Date.daysInMonth;
        }

        /// The first day of the month an instant falls in.
        pure MonthStart(at: Instant, zone: Zone): Date
          verify "A month starts on its first day" {
            (Instant("2026-02-11T12:00:00Z"), Zone.Utc) == Date("2026-02-01")
          }
        {
          return at.in(zone).Date.startOfMonth;
        }

        /// Midnight of the civil day an instant falls on.
        pure DayStart(at: Instant, zone: Zone): DateTime
          verify "A civil day starts at midnight" {
            (Instant("2026-02-11T12:00:00Z"), Zone.Utc) == DateTime("2026-02-11T00:00:00")
          }
        {
          return at.in(zone).startOfDay;
        }

        /// The year and the day of the year an instant falls on.
        pure YearAndDayOfYear(at: Instant, zone: Zone): Integer
          verify "The 43rd day of 2026" {
            (Instant("2026-02-11T23:30:00Z"), Zone.Of("Europe/Stockholm")) == 2026043
          }
        {
          let d = at.in(zone).Date;
          return d.Year * 1000 + d.DayOfYear;
        }

        /// A weekday, named as a word rather than a number.
        pure WeekdayName(at: Instant, zone: Zone): String
          verify "Each day names itself" {
            (Instant("2026-06-08T12:00:00Z"), Zone.Utc) == "Mon"
            (Instant("2026-06-14T12:00:00Z"), Zone.Utc) == "Sun"
          }
        {
          return match at.in(zone).Date.DayOfWeek {
            Monday => "Mon"
            Tuesday => "Tue"
            Wednesday => "Wed"
            Thursday => "Thu"
            Friday => "Fri"
            Saturday => "Sat"
            Sunday => "Sun"
          };
        }

        /// UTC needs no bundled zone data.
        pure HourInUtc(at: Instant): Integer
          verify "UTC shifts nothing" {
            (Instant("2026-06-11T12:00:00Z")) == 12
          }
        {
          return at.in(Zone.Utc).Time.Hour;
        }

        /// A stated offset needs no bundled zone data either.
        pure HourInFixedOffset(at: Instant): Integer
          verify "A stated offset shifts by itself" {
            (Instant("2026-06-11T12:00:00Z")) == 17
          }
        {
          return at.in(Zone.FixedOffset(5, 30)).Time.Hour;
        }

        /// A named zone reads the bundled release.
        pure HourInNamedZone(at: Instant): Integer
          verify "Stockholm is two hours ahead in June" {
            (Instant("2026-06-11T12:00:00Z")) == 14
          }
        {
          return at.in(Zone.Of("Europe/Stockholm")).Time.Hour;
        }
        """;

    private static readonly Lazy<Assembly> Compiled = new(CompileFixture);

    private static readonly Zone Stockholm = Zone.Of("Europe/Stockholm")!;

    // -------------------------------------------------------------------------
    // The projection, across a transition in both directions
    // -------------------------------------------------------------------------

    /// <summary>
    /// The window is stated one time, in one zone, and the answer follows the
    /// bundled release across a daylight-saving transition. The rows sit one
    /// second apart, so a projection that ignored the transition fails on the
    /// second row of the pair.
    /// </summary>
    [Theory]
    // Spring forward: 01:59:59 local is Sunday and before 02:00, so the window
    // is closed; one second later the clock reads 03:00 and it is open.
    [InlineData("2026-03-29T00:59:59Z", false)]
    [InlineData("2026-03-29T01:00:00Z", true)]
    // Autumn back: 02:59:59 local is inside the window, and one second later
    // the clock reads 02:00 — still Sunday, still inside.
    [InlineData("2026-10-25T00:59:59Z", true)]
    [InlineData("2026-10-25T01:00:00Z", true)]
    // The hour before midnight on Saturday is outside it in every direction.
    [InlineData("2026-03-28T22:59:59Z", false)]
    public void TheWindow_FollowsTheZoneAcrossADaylightSavingTransition(
        string instant, bool expected)
    {
        Assert.Equal(expected, Call<bool>("InDeletionWindow", At(instant), Stockholm));
    }

    /// <summary>
    /// The civil DAY rolls at a different instant in each zone, which is the
    /// whole reason the zone is a parameter.
    /// </summary>
    [Theory]
    [InlineData("UTC", 11L)]
    [InlineData("Europe/Stockholm", 12L)]
    [InlineData("America/New_York", 11L)]
    [InlineData("Australia/Sydney", 12L)]
    public void TheCivilDay_DependsOnTheZone(string id, long expected)
    {
        Assert.Equal(
            expected,
            Call<long>("DayNumber", At("2026-06-11T23:30:00Z"), Zone.Of(id)!));
    }

    // -------------------------------------------------------------------------
    // Every component member, over one instant
    // -------------------------------------------------------------------------

    /// <summary>
    /// 2026-02-11T23:30:00Z is 2026-02-12T00:30:00 in Stockholm — a Thursday,
    /// in a 28-day month. Every member is read from that one label, so a
    /// member that lowered to the wrong host projection fails here.
    /// </summary>
    [Fact]
    public void EveryComponent_ReadsTheZonelessLabel()
    {
        var at = At("2026-02-11T23:30:00Z");

        Assert.Equal(12L, Call<long>("DayNumber", at, Stockholm));
        Assert.Equal(0L, Call<long>("HourOf", at, Stockholm));
        Assert.Equal(new DateOnly(2026, 2, 1), Call<DateOnly>("MonthStart", at, Stockholm));
        Assert.Equal(new DateOnly(2026, 2, 28), Call<DateOnly>("MonthEnd", at, Stockholm));
        Assert.Equal(28L, Call<long>("MonthLength", at, Stockholm));
        Assert.Equal(
            new DateTime(2026, 2, 12, 0, 0, 0, DateTimeKind.Unspecified),
            Call<DateTime>("DayStart", at, Stockholm));
        Assert.Equal((2026 * 1000) + 43L, Call<long>("YearAndDayOfYear", at, Stockholm));
        Assert.Equal("Thu", Call<string>("WeekdayName", at, Stockholm));
    }

    /// <summary>
    /// A leap year moves `endOfMonth` and `daysInMonth`, so both are read on
    /// one, against the same rule.
    /// </summary>
    [Fact]
    public void TheEndOfAMonth_FollowsTheCalendar()
    {
        var at = At("2028-02-11T12:00:00Z");

        Assert.Equal(new DateOnly(2028, 2, 29), Call<DateOnly>("MonthEnd", at, Zone.Utc));
        Assert.Equal(29L, Call<long>("MonthLength", at, Zone.Utc));
    }

    /// <summary>The seven arms map to seven answers, and every one is reached.
    /// A weekday that fell to the wrong arm would collapse two rows onto
    /// one.</summary>
    [Fact]
    public void EveryWeekday_ReachesItsOwnArm()
    {
        var names = Enumerable.Range(0, 7)
            .Select(offset => Call<string>(
                "WeekdayName", At("2026-06-08T12:00:00Z").AddDays(offset), Zone.Utc))
            .ToArray();

        Assert.Equal(["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"], names);
    }

    // -------------------------------------------------------------------------
    // The three constructors
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("HourInUtc", 12L)]
    [InlineData("HourInFixedOffset", 17L)]
    [InlineData("HourInNamedZone", 14L)]
    public void EveryZoneConstructor_ReachesTheProjection(string rule, long expected)
    {
        Assert.Equal(expected, Call<long>(rule, At("2026-06-11T12:00:00Z")));
    }

    // -------------------------------------------------------------------------
    // Harness
    // -------------------------------------------------------------------------

    private static DateTimeOffset At(string text) =>
        DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    private static T Call<T>(string name, params object[] arguments)
    {
        var functions = Compiled.Value.GetType("Test.Zoned.ZonedFunctions")
            ?? throw new InvalidOperationException("functions class not emitted");
        var method = functions.GetMethod(name, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{name} not emitted");
        return (T)method.Invoke(null, arguments)!;
    }

    private static Assembly CompileFixture()
    {
        var module = TrulicParser.Parse(Fixture);
        var analysis = SemanticAnalyzer.Analyze([module]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"  {d.Code} ({d.Location.Line},{d.Location.Column}): {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis reported errors:\n" + string.Join("\n", errors));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "Zoned_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var stream = new MemoryStream();
        var result = CompilationCache.Emit(compilation, stream);
        Assert.True(
            result.Success,
            "Emitted code failed to compile:\n" + string.Join(
                "\n",
                result.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));
        return Assembly.Load(stream.ToArray());
    }
}
