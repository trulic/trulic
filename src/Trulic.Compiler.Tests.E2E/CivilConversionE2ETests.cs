using System;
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
/// The conversion UP from a civil label to the timeline, taken to execution
/// (#797, ADR-0029).
/// <para>
/// Analysis passing does not mean the emitted C# compiles, and
/// compiling does not mean it answers. Every case here runs analysis, feeds
/// the emitted C# to Roslyn, and then EXECUTES it.
/// </para>
/// <para>
/// Every rule names its zone and every assertion states its own expected
/// value. Nothing here reads <c>TimeZoneInfo.Local</c> or converts
/// implicitly, so no answer moves with the machine zone — which matters
/// because the CI zone matrix runs on a push to main and not on a pull
/// request, so a machine-zone dependency would redden main after merge.
/// </para>
/// </summary>
public class CivilConversionE2ETests
{
    private const string Fixture = """
        module Test.Civil

        /// The instant a civil label names, refusing a label the zone does not
        /// name exactly one instant for.
        pure StartOfBillingDay(local: LocalDateTime, zone: Zone): Instant
          rejects DaylightSavingFault
          verify "A label a zone names one instant for" {
            (LocalDateTime("2026-06-11T02:30:00"), Zone.Of("Europe/Stockholm"))
              == Instant("2026-06-11T00:30:00Z")
            (LocalDateTime("2026-03-29T02:30:00"), Zone.Of("Europe/Stockholm"))
              rejects DaylightSavingFault.SkippedByDaylightSaving
            (LocalDateTime("2026-10-25T02:30:00"), Zone.Of("Europe/Stockholm"))
              rejects DaylightSavingFault.AmbiguousByDaylightSaving
          }
        {
          return local.at(zone);
        }

        /// The earliest instant a label could name. Total.
        pure EarliestFor(local: LocalDateTime, zone: Zone): Instant
          verify "A stated policy answers for every label" {
            (LocalDateTime("2026-06-11T02:30:00"), Zone.Of("Europe/Stockholm"))
              == Instant("2026-06-11T00:30:00Z")
            (LocalDateTime("2026-10-25T02:30:00"), Zone.Of("Europe/Stockholm"))
              == Instant("2026-10-25T00:30:00Z")
          }
        {
          return local.atEarlier(zone);
        }

        /// The latest instant a label could name. Total.
        pure LatestFor(local: LocalDateTime, zone: Zone): Instant
          verify "A stated policy answers for every label" {
            (LocalDateTime("2026-06-11T02:30:00"), Zone.Of("Europe/Stockholm"))
              == Instant("2026-06-11T00:30:00Z")
            (LocalDateTime("2026-10-25T02:30:00"), Zone.Of("Europe/Stockholm"))
              == Instant("2026-10-25T01:30:00Z")
          }
        {
          return local.atLater(zone);
        }

        /// The conversion reached through a `let`, so the propagation is
        /// exercised where the value is bound rather than returned.
        pure MinuteOfDayAt(local: LocalDateTime, zone: Zone): Integer
          rejects DaylightSavingFault
          verify "The label converts and the instant projects back" {
            (LocalDateTime("2026-06-11T02:30:00"), Zone.Of("Europe/Stockholm")) == 150
            (LocalDateTime("2026-03-29T02:30:00"), Zone.Of("Europe/Stockholm"))
              rejects DaylightSavingFault.SkippedByDaylightSaving
            (LocalDateTime("2026-10-25T02:30:00"), Zone.Of("Europe/Stockholm"))
              rejects DaylightSavingFault.AmbiguousByDaylightSaving
          }
        {
          let at = local.at(zone);
          let back = at.in(zone).Time;
          return back.Hour * 60 + back.Minute;
        }

        /// The same conversion, reached with a zone the caller names — so a
        /// zone that needs no bundled data is one call rather than one rule.
        pure ConvertIn(local: LocalDateTime, zone: Zone): Instant
          rejects DaylightSavingFault
          verify "UTC has no gap and no overlap; a zone with both still does" {
            (LocalDateTime("2026-03-29T02:30:00"), Zone.Utc)
              == Instant("2026-03-29T02:30:00Z")
            (LocalDateTime("2026-10-25T02:30:00"), Zone.Utc)
              == Instant("2026-10-25T02:30:00Z")
            (LocalDateTime("2026-03-29T02:30:00"), Zone.Of("Europe/Stockholm"))
              rejects DaylightSavingFault.SkippedByDaylightSaving
            (LocalDateTime("2026-10-25T02:30:00"), Zone.Of("Europe/Stockholm"))
              rejects DaylightSavingFault.AmbiguousByDaylightSaving
          }
        {
          return local.at(zone);
        }

        pure InFixedOffset(local: LocalDateTime): Instant
          verify "The label gives one instant" {
            (LocalDateTime("2026-03-29T02:30:00")) == Instant("2026-03-29T00:30:00Z")
          }
        {
          let offset = Zone.FixedOffset(2, 0);
          let saved = offset;
          let offset = Zone.Of("Europe/Stockholm");
          return local.at(saved);
        }

        pure NextDay(day: Date): Date
          verify "Cross a month end" {
            (Date("2024-01-31")) == Date("2024-02-01")
          }
        {
          return day.plus(CalendarDuration.Of(0, 0, 1));
        }
        """;

    private static readonly Lazy<Assembly> Compiled = new(CompileFixture);

    private static readonly Zone Stockholm = Zone.Of("Europe/Stockholm")!;
    private static readonly Zone Auckland = Zone.Of("Pacific/Auckland")!;

    // -------------------------------------------------------------------------
    // The label one instant answers for
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("2026-06-11T02:30:00", "2026-06-11T00:30:00Z")]
    [InlineData("2026-01-15T08:00:00", "2026-01-15T07:00:00Z")]
    // Either side of the spring-forward jump, one second outside the gap.
    [InlineData("2026-03-29T01:59:59", "2026-03-29T00:59:59Z")]
    [InlineData("2026-03-29T03:00:00", "2026-03-29T01:00:00Z")]
    public void AnOrdinaryLabel_Converts(string local, string expected)
    {
        var at = Convert("StartOfBillingDay", Label(local), Stockholm);

        Assert.True(at.IsOk, $"'{local}' was refused");
        Assert.Equal(Instant(expected), at.Value);
    }

    // -------------------------------------------------------------------------
    // The two labels that name no single instant
    // -------------------------------------------------------------------------

    [Fact]
    public void AGapLabel_RejectsAsSkipped()
    {
        var at = Convert("StartOfBillingDay", Label("2026-03-29T02:30:00"), Stockholm);

        Assert.True(at.IsError);
        Assert.Equal(DaylightSavingFault.SkippedByDaylightSaving, at.Error);
    }

    [Fact]
    public void AnOverlapLabel_RejectsAsAmbiguous()
    {
        var at = Convert("StartOfBillingDay", Label("2026-10-25T02:30:00"), Stockholm);

        Assert.True(at.IsError);
        Assert.Equal(DaylightSavingFault.AmbiguousByDaylightSaving, at.Error);
    }

    /// <summary>
    /// The zone the rule is GIVEN decides, so the same label rejects in one
    /// zone and converts in another. This is the fact a machine-zone
    /// conversion cannot state.
    /// </summary>
    [Fact]
    public void TheZoneArgument_DecidesWhetherALabelConverts()
    {
        var gap = Label("2026-03-29T02:30:00");

        Assert.True(Convert("StartOfBillingDay", gap, Stockholm).IsError);
        Assert.True(Convert("StartOfBillingDay", gap, Auckland).IsOk);
        Assert.True(Convert("StartOfBillingDay", gap, Zone.Utc).IsOk);

        var southern = Label("2026-09-27T02:30:00");

        Assert.True(Convert("StartOfBillingDay", southern, Auckland).IsError);
        Assert.True(Convert("StartOfBillingDay", southern, Stockholm).IsOk);
    }

    // -------------------------------------------------------------------------
    // The two total alternatives
    // -------------------------------------------------------------------------

    /// <summary>On an ORDINARY label the two policies must AGREE — the silence
    /// half of the rule, executed rather than asserted about.</summary>
    [Theory]
    [InlineData("2026-06-11T02:30:00", "2026-06-11T00:30:00Z")]
    [InlineData("2026-01-15T08:00:00", "2026-01-15T07:00:00Z")]
    public void OnAnOrdinaryLabel_TheTwoPoliciesAgree(string local, string expected)
    {
        Assert.Equal(Instant(expected), Call<DateTimeOffset>("EarliestFor", Label(local), Stockholm));
        Assert.Equal(Instant(expected), Call<DateTimeOffset>("LatestFor", Label(local), Stockholm));
    }

    /// <summary>Across a gap and across an overlap they must DISAGREE, or the
    /// policy states nothing.</summary>
    [Theory]
    [InlineData("2026-03-29T02:30:00", "2026-03-29T00:30:00Z", "2026-03-29T01:30:00Z")]
    [InlineData("2026-10-25T02:30:00", "2026-10-25T00:30:00Z", "2026-10-25T01:30:00Z")]
    public void AcrossATransition_TheTwoPoliciesDiffer(
        string local, string earlier, string later)
    {
        Assert.Equal(Instant(earlier), Call<DateTimeOffset>("EarliestFor", Label(local), Stockholm));
        Assert.Equal(Instant(later), Call<DateTimeOffset>("LatestFor", Label(local), Stockholm));
    }

    // -------------------------------------------------------------------------
    // The conversion bound by a `let`, and the round trip
    // -------------------------------------------------------------------------

    [Fact]
    public void AConversionBoundByALet_PropagatesAndProjectsBack()
    {
        var ok = Convert<long>("MinuteOfDayAt", Label("2026-06-11T02:30:00"), Stockholm);
        Assert.True(ok.IsOk);
        Assert.Equal(150L, ok.Value);

        var gap = Convert<long>("MinuteOfDayAt", Label("2026-03-29T02:30:00"), Stockholm);
        Assert.True(gap.IsError);
        Assert.Equal(DaylightSavingFault.SkippedByDaylightSaving, gap.Error);
    }

    [Fact]
    public void UtcNeedsNoBundledData()
    {
        foreach (var (local, expected) in new[]
        {
            ("2026-03-29T02:30:00", "2026-03-29T02:30:00Z"),
            ("2026-10-25T02:30:00", "2026-10-25T02:30:00Z"),
        })
        {
            var at = Convert("ConvertIn", Label(local), Zone.Utc);
            Assert.True(at.IsOk);
            Assert.Equal(Instant(expected), at.Value);
        }
    }

    [Fact]
    public void ConstructorsThatRuleOutRejection_EmitUnwrappedValues()
    {
        Assert.Equal(Instant("2026-03-29T00:30:00Z"),
            Call<DateTimeOffset>("InFixedOffset", Label("2026-03-29T02:30:00")));
        Assert.Equal(new DateOnly(2024, 2, 1), Call<DateOnly>("NextDay", new DateOnly(2024, 1, 31)));
    }

    // -------------------------------------------------------------------------
    // Harness
    // -------------------------------------------------------------------------

    private static System.DateTime Label(string text) =>
        System.DateTime.ParseExact(
            text, "yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private static DateTimeOffset Instant(string text) =>
        DateTimeOffset.ParseExact(
            text,
            "yyyy-MM-dd'T'HH:mm:ss'Z'",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal
                | System.Globalization.DateTimeStyles.AdjustToUniversal);

    private static Result<DateTimeOffset, DaylightSavingFault> Convert(
        string name, params object[] arguments) =>
        Call<Result<DateTimeOffset, DaylightSavingFault>>(name, arguments);

    private static Result<T, DaylightSavingFault> Convert<T>(
        string name, params object[] arguments) =>
        Call<Result<T, DaylightSavingFault>>(name, arguments);

    private static T Call<T>(string name, params object[] arguments)
    {
        var functions = Compiled.Value.GetType("Test.Civil.CivilFunctions")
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
            "Civil_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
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
