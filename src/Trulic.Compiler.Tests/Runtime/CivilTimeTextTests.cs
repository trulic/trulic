using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>The texts of a <c>Date</c> and a <c>Time</c>. The boundary reader and the rule for a literal accept the same set.</summary>
public class CivilTimeTextTests
{
    [Theory]
    [InlineData("2026-01-20", true)]
    [InlineData("0001-01-01", true)]
    [InlineData("2024-02-29", true)]
    [InlineData("2026-02-29", false)]
    [InlineData("2026-1-2", false)]
    [InlineData("01/02/2026", false)]
    [InlineData("January 2", false)]
    [InlineData("2 January 2026", false)]
    [InlineData("2026-01-20T10:00:00", false)]
    [InlineData("2026-01-20T10:00:00Z", false)]
    [InlineData("09:30", false)]
    [InlineData(" 2026-01-20", false)]
    [InlineData("", false)]
    public void ADate_IsYearMonthDay(string text, bool accepted)
    {
        Assert.Equal(accepted, TrulicJson.TryCivilTime<DateOnly>(text, out var value));
        Assert.Equal(accepted ? text : "0001-01-01", TrulicText.Of(value));
        Assert.Equal(accepted, IsLiteral("Date", text));
    }

    [Theory]
    [InlineData("09:30", "09:30:00")]
    [InlineData("09:30:15", "09:30:15")]
    [InlineData("23:59:59.9999999", "23:59:59.9999999")]
    [InlineData("09:30:15.5", "09:30:15.5")]
    [InlineData("24:00", null)]
    [InlineData("9:30", null)]
    [InlineData("9:30 PM", null)]
    [InlineData("09:30:15.12345678", null)]
    [InlineData("09:30Z", null)]
    [InlineData("2026-01-20", null)]
    [InlineData("2026-01-20T09:30:00", null)]
    [InlineData("", null)]
    public void ATime_IsHoursMinutesAndSeconds(string text, string? written)
    {
        Assert.Equal(written is not null, TrulicJson.TryCivilTime<TimeOnly>(text, out var value));
        Assert.Equal(written ?? "00:00:00", TrulicText.Of(value));
        Assert.Equal(written is not null, IsLiteral("Time", text));
    }

    private static bool IsLiteral(string type, string text) =>
        ScalarLiteralTextRules.Check(type, text, "", new SourceLocation(1, 1)) is null;
}
