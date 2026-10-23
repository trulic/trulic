using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A string literal spells a scalar only where the position states the type
/// (#1241, D13, unchanged): <c>let start: Date = "2026-01-20"</c> is a
/// <c>Date</c>, and so is the literal at a <c>Date</c> slot. A
/// <c>let</c> that states no type is a <c>String</c>, and a later use as a
/// date does not make it one: the use is refused at the member, never
/// handed to the host.
/// </summary>
public class StringLiteralNotRetypedE2ETests
{
    [Fact]
    public void ALiteralWhereThePositionStatesTheType_IsThatScalar()
    {
        var rows = ListSlotElementGridTests.RunRows(["""
            module Test.Literal
            pure Next(): Date
              verify "next" { () == Date("2026-01-21") }
            {
              let start: Date = "2026-01-20";
              return start.plusClamping(CalendarDuration.Of(0, 0, 1));
            }
            pure Shift(d: Date): Date
              verify "a row" { ("2026-01-20") == Date("2026-01-21") }
            {
              return d.plusClamping(CalendarDuration.Of(0, 0, 1));
            }
            """], withActual: true);
        Assert.Equal(["next: Pass", "row: Pass"], rows);
    }

    [Fact]
    public void ALaterUseAsADate_DoesNotRetypeTheLiteral()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.Literal
            pure Next(): Date
              verify "next" { () == Date("2026-01-21") }
            {
              let start = "2026-01-20";
              return start.plusClamping(CalendarDuration.Of(0, 0, 1));
            }
            """)]).Diagnostics;
        var error = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("String", error.Message, StringComparison.Ordinal);
        Assert.Equal(6, error.Location.Line);
    }
}
