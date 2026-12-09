using System;
using System.Globalization;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// <c>TrulicDuration</c> is the single owner of "which texts name a
/// <c>Duration</c>". The compiler's literal rule reads it, and the generated
/// boundary parser calls it. Both accepted spellings and every refusal are
/// pinned here. A set only one side measures is a set that can drift.
/// </summary>
public class TrulicDurationTests
{
    [Theory]
    [InlineData("P180D", 180, 0, 0, 0)]
    [InlineData("PT1H30M", 0, 1, 30, 0)]
    [InlineData("P1DT2H", 1, 2, 0, 0)]
    [InlineData("PT45S", 0, 0, 0, 45)]
    [InlineData("PT0S", 0, 0, 0, 0)]
    [InlineData("P1DT2H3M4S", 1, 2, 3, 4)]
    public void AnIso8601Duration_ParsesToItsFixedLength(
        string text, int days, int hours, int minutes, int seconds)
    {
        Assert.Equal(TrulicDuration.Verdict.Iso, TrulicDuration.Classify(text));
        Assert.True(TrulicDuration.TryParse(text, out var value));
        Assert.Equal(new TimeSpan(days, hours, minutes, seconds), value);
    }

    [Theory]
    [InlineData("180.00:00:00", 180, 0, 0, 0)]
    [InlineData("01:30:00", 0, 1, 30, 0)]
    [InlineData("1.02:03:04", 1, 2, 3, 4)]
    [InlineData("-01:30:00", 0, -1, -30, 0)]
    public void DotNetTimeSpanText_ParsesToTheSameValue(
        string text, int days, int hours, int minutes, int seconds)
    {
        Assert.Equal(TrulicDuration.Verdict.DotNet, TrulicDuration.Classify(text));
        Assert.True(TrulicDuration.TryParse(text, out var value));
        Assert.Equal(new TimeSpan(days, hours, minutes, seconds), value);
    }

    /// <summary>
    /// A fractional second is exact to a tick and no finer. An eighth digit is
    /// REFUSED rather than rounded away. Dropping it silently would return a
    /// value the text does not name.
    /// </summary>
    [Fact]
    public void AFractionalSecond_IsExactToATickAndNoFiner()
    {
        Assert.True(TrulicDuration.TryParse("PT0.0000001S", out var oneTick));
        Assert.Equal(TimeSpan.FromTicks(1), oneTick);

        Assert.True(TrulicDuration.TryParse("PT1.5S", out var oneAndAHalf));
        Assert.Equal(TimeSpan.FromTicks(15_000_000), oneAndAHalf);

        Assert.Equal(TrulicDuration.Verdict.NotADuration, TrulicDuration.Classify("PT0.00000001S"));
    }

    /// <summary>
    /// A year or a month is not a fixed number of ticks. <c>P1M</c> is 28, 29,
    /// 30 or 31 days, depending on where it starts. No <c>TimeSpan</c> denotes
    /// one, and the verdict says which refusal it is.
    /// </summary>
    [Theory]
    [InlineData("P1Y")]
    [InlineData("P1M")]
    [InlineData("P1Y6M")]
    [InlineData("P1Y2M3D")]
    [InlineData("P1MT12H")]
    public void AYearOrAMonth_IsRefusedAsACalendarSpan(string text)
    {
        Assert.Equal(TrulicDuration.Verdict.CalendarSpan, TrulicDuration.Classify(text));
        Assert.False(TrulicDuration.TryParse(text, out _));
    }

    /// <summary>
    /// The calendar verdict claims a REASON: this length is not fixed. It may
    /// therefore fire only on a text that really names years or months.
    /// <para>
    /// A designator with no digit run in front of it names nothing. <c>PXM</c>
    /// is not a duration at all. Blaming the month's length there would answer
    /// a question its author did not ask.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("PXM")]
    [InlineData("PM")]
    [InlineData("PY")]
    [InlineData("P-1M")]
    [InlineData("P1.5Y")]
    public void AMalformedDatePart_IsNotACalendarSpan(string text)
    {
        Assert.Equal(TrulicDuration.Verdict.NotADuration, TrulicDuration.Classify(text));
        Assert.False(TrulicDuration.TryParse(text, out _));
    }

    /// <summary>
    /// The minutes in <c>PT1M</c> sit AFTER the <c>T</c>, so the calendar rule
    /// must not read them as months. One letter decides the whole verdict.
    /// </summary>
    [Fact]
    public void MinutesAfterTheDesignator_AreNotMonths()
    {
        Assert.Equal(TrulicDuration.Verdict.Iso, TrulicDuration.Classify("PT1M"));
        Assert.True(TrulicDuration.TryParse("PT1M", out var value));
        Assert.Equal(TimeSpan.FromMinutes(1), value);
    }

    /// <summary>
    /// <c>TimeSpan.TryParseExact("5", "c", …)</c> succeeds and reads 5 as FIVE
    /// DAYS. An author who writes a bare number intends no such reading. The
    /// colon is therefore required on top of the format.
    /// </summary>
    [Theory]
    [InlineData("5")]
    [InlineData("180")]
    [InlineData("-5")]
    public void ABareNumber_IsRefused(string text)
    {
        Assert.Equal(TrulicDuration.Verdict.NotADuration, TrulicDuration.Classify(text));
        Assert.False(TrulicDuration.TryParse(text, out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("P")]
    [InlineData("PT")]
    [InlineData("P1DT")]
    [InlineData("P2W")]
    [InlineData("2026-01-01")]
    [InlineData("1 day")]
    [InlineData("00:90:00")]
    [InlineData("180:00:00")]
    [InlineData("p180d")]
    public void AnythingOutsideBothSets_IsRefused(string text)
    {
        Assert.Equal(TrulicDuration.Verdict.NotADuration, TrulicDuration.Classify(text));
        Assert.False(TrulicDuration.TryParse(text, out _));
    }

    [Fact]
    public void ANullText_IsRefusedRatherThanThrowing()
    {
        Assert.Equal(TrulicDuration.Verdict.NotADuration, TrulicDuration.Classify(null));
        Assert.False(TrulicDuration.TryParse(null, out _));
    }

    /// <summary>
    /// The ISO reading composes in TICKS. A value larger than
    /// <see cref="TimeSpan.MaxValue"/> is refused, rather than wrapping into a
    /// small or negative duration.
    /// </summary>
    [Fact]
    public void AnIsoDurationBeyondTimeSpanRange_IsRefused()
    {
        Assert.True(TrulicDuration.TryParse("P10675199D", out var justInside));
        Assert.True(justInside > TimeSpan.FromDays(10_000_000));

        Assert.False(TrulicDuration.TryParse("P10675200D", out _));
        Assert.False(TrulicDuration.TryParse("P99999999999999999999D", out _));
    }

    /// <summary>
    /// The two spellings never compete. A leading <c>P</c> selects ISO, and
    /// anything else selects the .NET form, so no text has two readings.
    /// </summary>
    [Fact]
    public void ALeadingP_SelectsTheIsoReadingAlone()
    {
        Assert.Equal(TrulicDuration.Verdict.Iso, TrulicDuration.Classify("P1D"));
        Assert.Equal(TrulicDuration.Verdict.DotNet, TrulicDuration.Classify("1.00:00:00"));
        Assert.Equal(TrulicDuration.Verdict.NotADuration, TrulicDuration.Classify("P1.00:00:00"));
    }

    /// <summary>
    /// The property <c>TrulicText</c> states for every type with a literal
    /// spelling: the rendered text parses back to the same value. The samples
    /// are the range ends and zero, where a round trip breaks first.
    /// </summary>
    [Fact]
    public void TheRenderedText_ParsesBackToTheSameValue()
    {
        foreach (var value in new[]
                 {
                     TimeSpan.Zero, TimeSpan.MaxValue, TimeSpan.MinValue,
                     TimeSpan.FromTicks(-1), TimeSpan.FromDays(180),
                     new TimeSpan(1, 2, 3, 4, 5),
                 })
        {
            var text = TrulicText.Of(value);
            Assert.True(TrulicDuration.TryParse(text, out var back),
                $"`{text}` is not a text this parser accepts.");
            Assert.Equal(value, back);
        }
    }

    [Fact]
    public void ARenderedDuration_UsesTheInvariantRoundTripSpelling()
    {
        Assert.Equal("180.00:00:00", TrulicText.Of(TimeSpan.FromDays(180)));
        Assert.Equal("01:30:00", TrulicText.Of(TimeSpan.FromHours(1.5)));
        Assert.Equal("-01:30:00", TrulicText.Of(TimeSpan.FromHours(-1.5)));
    }

    [Fact]
    public void Parse_ThrowsAndNamesBothSpellings()
    {
        var ex = Assert.Throws<FormatException>(() => TrulicDuration.Parse("1 day"));
        Assert.Contains("P180D", ex.Message, StringComparison.Ordinal);
        Assert.Contains("180.00:00:00", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_ReturnsTheValueForAnAcceptedText()
    {
        Assert.Equal(TimeSpan.FromDays(180), TrulicDuration.Parse("P180D"));
        Assert.Equal(TimeSpan.FromDays(180), TrulicDuration.Parse("180.00:00:00"));
    }

    /// <summary>
    /// The set is a function of the VALUE alone, like every other rule in this
    /// tier. No ambient culture reaches it. A culture whose number and time
    /// separators differ would show a leak.
    /// </summary>
    [Fact]
    public void TheAcceptedSet_DoesNotDependOnTheAmbientCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.True(TrulicDuration.TryParse("PT1.5S", out var iso));
            Assert.Equal(TimeSpan.FromSeconds(1.5), iso);
            Assert.True(TrulicDuration.TryParse("01:30:00", out var dotNet));
            Assert.Equal(TimeSpan.FromMinutes(90), dotNet);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
