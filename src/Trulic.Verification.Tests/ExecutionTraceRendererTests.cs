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
    public void Empty_Trace_Renders_Nothing()
    {
        Assert.Empty(ExecutionTraceRenderer.Render(ExecutionTrace.Empty));
    }
}
