using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.Analysis;

public class ScalarLiteralTextRulesTests
{
    [Theory]
    [InlineData("2026-01-01T00:00:00Z")]
    [InlineData("2026-01-01T02:00:00+02:00")]
    [InlineData("2025-12-31T19:00:00-05:00")]
    public void ZonedDateTime_LeadsWithInstantAndExplainsTheZonelessBoundary(string text)
    {
        var location = new SourceLocation(2, 30);
        var diagnostic = ScalarLiteralTextRules.Check(
            "LocalDateTime", text, "the declared type of field 'When'", location);

        Assert.NotNull(diagnostic);
        Assert.Equal(DiagnosticCodes.ZonedDateTimeLiteral, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(location, diagnostic.Location);
        Assert.Equal(
            $"Literal \"{text}\" cannot be a `LocalDateTime` — the declared type of field 'When'. " +
            "A `LocalDateTime` is a `Date` and a `Time` with no zone: " +
            "it carries a zone, and a `LocalDateTime` holds none — write an `Instant` if this is " +
            "a point in time, or remove the 'Z' or the offset if it is a zoneless label " +
            "(a `LocalDateTime` field then accepts a host value with no offset, which an `Instant` refuses).",
            diagnostic.Message);
    }

    [Fact]
    public void MalformedDateTime_KeepsTheZonelessFormatRemedy()
    {
        var diagnostic = ScalarLiteralTextRules.Check(
            "LocalDateTime", "not a date", "the declared type of field 'When'", new SourceLocation(2, 30));

        Assert.NotNull(diagnostic);
        Assert.Equal(DiagnosticCodes.ZonedDateTimeLiteral, diagnostic.Code);
        Assert.Equal(
            "Literal \"not a date\" cannot be a `LocalDateTime` — the declared type of field 'When'. " +
            "A `LocalDateTime` is a `Date` and a `Time` with no zone: " +
            "it is outside the accepted ISO 8601 zoneless formats — write a date and a time " +
            "with no zone, as in '2026-01-01T09:30:00'.",
            diagnostic.Message);
    }

    [Fact]
    public void ZonelessDateTime_NeedsNoRemedy()
    {
        Assert.Null(ScalarLiteralTextRules.Check(
            "LocalDateTime", "2026-01-01T09:30:00", "the declared type of field 'When'", new SourceLocation(2, 30)));
    }
}
