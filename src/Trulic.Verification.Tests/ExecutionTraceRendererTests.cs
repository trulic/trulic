using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>#344 — plain-text rendering of a captured value-level trace.</summary>
public class ExecutionTraceRendererTests
{
    [Fact]
    public void Renders_Bindings_As_Name_Equals_Value()
    {
        var trace = new ExecutionTrace(
            new[]
            {
                new BindingValue(0, "amount", "90", Pii: false),
                new BindingValue(1, "total", "100", Pii: false),
            },
            new List<BranchStep>());

        var lines = ExecutionTraceRenderer.Render(trace);

        Assert.Equal("values:", lines[0]);
        Assert.Contains("  amount = 90", lines);
        Assert.Contains("  total = 100", lines);
    }

    [Fact]
    public void Marks_Pii_Bindings_But_Still_Shows_Value()
    {
        var trace = new ExecutionTrace(
            new[] { new BindingValue(0, "email", "ada@example.com", Pii: true) },
            new List<BranchStep>());

        var line = ExecutionTraceRenderer.Render(trace).Single(l => l.Contains("email"));

        Assert.Contains("ada@example.com", line);
        Assert.Contains("@PII", line);
    }

    [Fact]
    public void Renders_Branch_Path()
    {
        var trace = new ExecutionTrace(
            new List<BindingValue>(),
            new[] { new BranchStep(0, 1), new BranchStep(2, 0) });

        var path = ExecutionTraceRenderer.Render(trace).Single(l => l.StartsWith("path:"));

        Assert.Contains("b0→1", path);
        Assert.Contains("b2→0", path);
    }

    [Fact]
    public void Splits_Multiline_Binding_Values_So_Every_Line_Is_Newline_Free()
    {
        var trace = new ExecutionTrace(
            new[] { new BindingValue(0, "addr", "Line1\nLine2", Pii: true) },
            new List<BranchStep>());

        var lines = ExecutionTraceRenderer.Render(trace);

        // No output line carries an embedded newline, so each surface can
        // indent/style every line uniformly.
        Assert.All(lines, l => Assert.DoesNotContain("\n", l));
        Assert.Contains(lines, l => l.Contains("addr = Line1"));
        Assert.Contains(lines, l => l.TrimEnd().EndsWith("Line2  @PII"));
    }

    [Fact]
    public void Empty_Trace_Renders_Nothing()
    {
        Assert.Empty(ExecutionTraceRenderer.Render(ExecutionTrace.Empty));
    }

    [Fact]
    public void Null_Trace_Renders_Nothing()
    {
        Assert.Empty(ExecutionTraceRenderer.Render(null));
    }
}
