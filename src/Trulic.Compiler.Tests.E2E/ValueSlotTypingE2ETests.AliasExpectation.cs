using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A text on the expected side of a verify row at an alias over a timeline
/// type compares at the base's host type (#796, #1241): the manifest cast both
/// sides to <c>string</c> (CS0030).
/// </summary>
public partial class ValueSlotTypingE2ETests
{
    private const string Timeline = """
        module Test.Timeline

        type Stamp: Instant

        type Window: Duration

        pure Shift(at: Stamp, a: Stamp, b: Stamp): Stamp
          verify "the same instant" {
            ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z") == "2026-01-01T00:00:00Z"
          }
          verify "a day later" {
            ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-02T00:00:00Z") == "2026-01-02T00:00:00Z"
          }
          verify "not the same instant" {
            ("2026-01-01T00:00:00Z", "2026-01-01T00:00:00Z", "2026-01-02T00:00:00Z") != "2026-01-01T00:00:00Z"
          }
        {
          return at + (b - a);
        }

        pure Scale(unit: Window, count: Integer): Window
          verify "two hours" {
            ("PT1H", 2) == "PT2H"
          }
        {
          return unit * count;
        }
        """;

    [Fact]
    public void ATextExpectationAtAnAliasOverATimelineType_ComparesAtItsBase() =>
        AssertRowsPass(Timeline);

    [Fact]
    public void ATextThatNamesNoInstant_AtAnAliasOverInstant_IsRefusedByTheInstantTextRule() =>
        AssertRefused(
            Timeline.Replace("== \"2026-01-02T00:00:00Z\"", "== \"tomorrow\"", StringComparison.Ordinal),
            DiagnosticCodes.InstantLiteralWithoutOffset);
}
