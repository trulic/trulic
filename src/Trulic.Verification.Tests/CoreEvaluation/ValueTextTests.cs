using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Verification.Internal;
using Xunit;

namespace Trulic.Verification.Tests.CoreEvaluation;

/// <summary>The text that a failed row gives for its expected and its actual value (language reference §3.1.2).</summary>
public sealed class ValueTextTests
{
    [Theory]
    [InlineData("Time", "Time(\"09:30:01\")", "Time(\"09:30:02\")", "09:30:01", "09:30:02")]
    [InlineData("Late", "Late(\"09:30:01\")", "Late(\"09:30:02\")", "09:30:01", "09:30:02")]
    [InlineData("Date", "Date(\"2026-02-01\")", "Date(\"2026-01-02\")", "2026-02-01", "2026-01-02")]
    [InlineData("Instant", "Instant(\"2026-02-01T00:00:00.1Z\")", "Instant(\"2026-02-01T00:00:00Z\")",
        "2026-02-01T00:00:00.1000000+00:00", "2026-02-01T00:00:00.0000000+00:00")]
    [InlineData("LocalDateTime", "LocalDateTime(\"2026-02-01T00:00:01\")", "LocalDateTime(\"2026-02-01T00:00:01.5\")",
        "2026-02-01T00:00:01", "2026-02-01T00:00:01.5")]
    [InlineData("Boolean", "true", "false", "true", "false")]
    [InlineData("List<String>", "[\"a, b\"]", "[\"a\", \"b\"]", "[\"a, b\"]", "[\"a\", \"b\"]")]
    [InlineData("List<Late>", "[Late(\"09:30:01\")]", "[Late(\"09:30:02\")]", "[09:30:01]", "[09:30:02]")]
    [InlineData("Option<Label>", "Some(Label(\"None\"))", "None", "Some(\"None\")", "None")]
    [InlineData("Option<Date>", "Some(Date(\"2026-02-01\"))", "Some(Date(\"2026-01-02\"))", "Some(2026-02-01)", "Some(2026-01-02)")]
    [InlineData("Slot", "Slot { Name: \"a, On = true\", On: true, At: \"09:30:01\" }", "Slot { Name: \"a\", On: true, At: \"09:30:01\" }",
        "Slot { Name = \"a, On = true\", On = true, At = 09:30:01 }", "Slot { Name = \"a\", On = true, At = 09:30:01 }")]
    [InlineData("Move", "Move.To(\"09:30:01\")", "Move.To(\"09:30:02\")", "To(09:30:01)", "To(09:30:02)")]
    public void AFailedRow_TellsItsTwoValuesApart(string type, string actual, string expected, string actualText, string expectedText)
    {
        var (modules, paths) = CoreEvaluatorDifferentialTests.Analyze([("text.trulic", $$"""
            module Demo.ValueText

            type Late: Time
            type Label: String

            shape Slot {
              Name: Label
              On: Boolean
              At: Time
            }

            union Move {
              To(At: Late)
              Stay
            }

            pure Same(x: {{type}}): {{type}} {
              return x
              verify "a" { ({{actual}}) == {{expected}} }
            }
            """)]);

        var row = Assert.Single(CoreEvaluatorParity.Run(CoreEvaluator.Build(modules, paths, config: null), filter: null, default));
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);

        Assert.True(comparison is { Ran: true, Compared: 1, Mismatches.Count: 0, Refusals.Count: 0 }, comparison.Report);
        Assert.Equal((actualText, expectedText), (row.Result!.Actual, row.Result.Expected));
    }
}
