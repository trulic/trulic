using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class DocTransitionCheckIdentityTests
{
    [Fact]
    public void SourceArrows_HaveDistinctChecks_AndBothProjectionsAgree()
    {
        var module = TrulicParser.Parse("""
            module Test.CheckIdentity
            error Fault { Bad }
            union State {
              Draft
              Paid
              Closed
              transitions {
                Pay(n: Integer) {
                  Draft => Paid when n > 1
                    check "first-limit" n < 20 rejects Fault.Bad
                    check n < 30 rejects Fault.Bad
                  Draft => Paid when n > 0
                    check "second-limit" n < 20 rejects Fault.Bad
                    check n < 30 rejects Fault.Bad
                  Draft => Paid
                    check "zero-limit" n == 0 rejects Fault.Bad
                    check n >= 0 rejects Fault.Bad
                }
                Close(n: Integer): [Draft, Paid] => Closed
                  check n == 0 rejects Fault.Bad
              }
            }
            """);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var union = DocSystemBuilder.Build(analysis.Modules, analysis).System.Modules.Single().Unions.Single();
        var graph = union.TransitionGraph!.Transitions.SelectMany(e => e.Checks).Select(c => c.Anchor).ToArray();
        var coverage = union.TransitionCoverage!.Cells.SelectMany(c => c.Arrows).SelectMany(a => a.Checks).Select(c => c.Anchor).ToArray();
        Assert.Equal(8, graph.Length);
        Assert.Equal(8, coverage.Length);
        Assert.Equal(8, coverage.Distinct().Count());
        Assert.Equal(graph.Order(), coverage.Order());
        Assert.Equal(new[]
        {
            "#/unions/State/transitions/Pay/Draft-Paid/arrow/1/check/first-limit",
            "#/unions/State/transitions/Pay/Draft-Paid/arrow/1/check/1",
            "#/unions/State/transitions/Pay/Draft-Paid/arrow/2/check/second-limit",
            "#/unions/State/transitions/Pay/Draft-Paid/arrow/2/check/1",
            "#/unions/State/transitions/Pay/Draft-Paid/arrow/3/check/zero-limit",
            "#/unions/State/transitions/Pay/Draft-Paid/arrow/3/check/1",
            "#/unions/State/transitions/Close/Draft-Closed/check/0",
            "#/unions/State/transitions/Close/Paid-Closed/check/0",
        }, coverage);
        foreach (var cell in union.TransitionCoverage.Cells)
            foreach (var arrow in cell.Arrows)
                Assert.Equal(union.TransitionGraph.Transitions.Single(edge => edge.From == cell.State
                    && edge.To == arrow.To && edge.Name == cell.Command && edge.When == arrow.When).Checks, arrow.Checks);
        Assert.Contains("#/unions/State/transitions/Close/Draft-Closed/check/0", coverage);
        Assert.Contains("#/unions/State/transitions/Close/Paid-Closed/check/0", coverage);
    }
}
