using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.Tests.Analysis;

public class NumericNarrowingRootContextTests
{
    [Theory]
    [InlineData("union")]
    [InlineData("shape")]
    [InlineData("entity")]
    public void TransitionForallRoots_HaveTransitionSlots_InBothAnalyzerPaths(string kind)
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RowRoots", kind + ".trulic"));
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var direct = NumericNarrowingAnalyzer.Analyze(module, symbols);
        var full = SemanticAnalyzer.Analyze([module]);
        var analysis = ModuleAnalysis.Build(module);
        var (_, _, transitions, host) = Assert.Single(TransitionClaims.Blocks(module));
        var block = Assert.Single(transitions.ForallBlocks);
        var row = Assert.Single(block.Assertions);
        var call = Assert.IsType<CallExpr>(row.Inputs[0]);
        var symbol = Assert.IsType<Symbol.Transition>(analysis.Typed.SymbolOf(call.Target));
        Assert.Equal("Take", symbol.Name);
        Assert.Equal(kind == "union" ? "Door" : "Seat", symbol.Owner!.Type.Name);
        Assert.Equal(kind == "union" ? "Door" : "Seat", analysis.Typed.TypeOf(call)!.Type.Name);
        var binding = Assert.Single(block.Bindings);
        Assert.Equal("Integer", TransitionClaims.BindingType(binding, TransitionClaims.EntryOf(block, transitions), host)!.Format());
        Assert.True(direct.Count == 0 && full.Diagnostics.Count == 0,
            JsonSerializer.Serialize(new { Direct = direct, Full = full.Diagnostics }));
        Assert.Empty(direct);
        Assert.Empty(full.Diagnostics);
    }
    public static IEnumerable<object[]> OwnershipCells()
    {
        foreach (var kind in new[] { "union", "shape", "entity" })
        foreach (var quantified in new[] { false, true })
        foreach (var route in new[] { "absent", "local", "imported" })
        foreach (var explicitBinding in new[] { false, true })
        {
            if (!quantified && !explicitBinding) continue;
            yield return [kind, quantified, route, explicitBinding];
        }
    }

    [Fact]
    public void OwnershipPopulation_ExcludesOnlyDuplicateUnquantifiedBindingModes()
    {
        Assert.Equal(36, 3 * 2 * 3 * 2);
        Assert.Equal(27, OwnershipCells().Count());
        Assert.Equal(9, OwnershipCells().Count(cell => !(bool)cell[1]));
        Assert.Equal(18, OwnershipCells().Count(cell => (bool)cell[1]));
    }

    private static string[] Sources(string kind, bool quantified, string route, bool explicitBinding)
    {
        var original = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RowRoots", kind + ".trulic")).ReplaceLineEndings("\n");
        var lines = original.Split('\n');
        var function = Assert.Single(lines, line => line.StartsWith("pure Take(", StringComparison.Ordinal));
        var caller = original.Replace(function + "\n", "", StringComparison.Ordinal);
        if (route == "local") caller = original;
        if (route == "imported") caller = caller.Replace("module Probe.Owners\n", "module Probe.Owners\nimport Probe.Competitor { Take }\n", StringComparison.Ordinal);
        if (!quantified) caller = string.Join("\n", caller.Split('\n').Where(line => !line.StartsWith("verify \"all\"", StringComparison.Ordinal)));
        if (!explicitBinding) caller = caller.Replace("forall (n: Integer)", "forall (n)", StringComparison.Ordinal);
        return route == "imported" ? ["module Probe.Competitor\ntag Secret propagates blocks [Logging]\n" + function, caller] : [caller];
    }

    private static (IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> Direct, AnalysisResult Full) AnalyzeBoth(string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var module = modules[^1];
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var direct = NumericNarrowingAnalyzer.Analyze(module, symbols, modules);
        return (direct, SemanticAnalyzer.Analyze(modules));
    }

    [Theory]
    [MemberData(nameof(OwnershipCells))]
    public void EveryRootContext_PreservesItsOwner(string kind, bool quantified, string route, bool explicitBinding)
    {
        var (direct, full) = AnalyzeBoth(Sources(kind, quantified, route, explicitBinding));
        Assert.True(direct.Count == 0 && full.Diagnostics.Count == 0, JsonSerializer.Serialize(new { Direct = direct, Full = full.Diagnostics }));
        Assert.Empty(direct);
        Assert.Empty(full.Diagnostics);
    }

    [Theory]
    [InlineData("ordinary", "function 'Take'", "Door.Open")]
    [InlineData("nested", "function 'Keep'", "\"bad\"")]
    [InlineData("parameter", "transition 'Take'", "true")]
    [InlineData("receiver", "transition 'Take'", "0")]
    public void PayloadOnlyRoots_PreserveGenuineSlotErrors(string fault, string owner, string written)
    {
        var source = Sources("union", false, "local", true).Single();
        if (fault == "ordinary")
            source += "\npure Real(n: Integer): Integer verify \"own\" { (1) == 1 } { return Take(Door.Open, 1); }";
        if (fault == "nested")
            source = source.Replace("Take(Door.Open, 9137)", "Take(Door.Open, Keep(\"bad\"))", StringComparison.Ordinal)
                + "\npure Keep(pin: Integer): Integer verify \"own\" { (1) == 1 } { return pin; }";
        if (fault == "parameter") source = source.Replace("Take(Door.Open, 9137)", "Take(Door.Open, true)", StringComparison.Ordinal);
        if (fault == "receiver") source = source.Replace("Take(Door.Open, 9137)", "Take(0, 9137)", StringComparison.Ordinal);
        var (direct, full) = AnalyzeBoth([source]);
        var error = Assert.Single(direct);
        Assert.Equal(fault is "nested" or "parameter" ? "TRULIC2115" : "TRULIC2147", error.Code);
        Assert.Contains(owner, error.Message, StringComparison.Ordinal);
        var lines = source.Split('\n');
        Assert.Equal(written, lines[error.Location.Line - 1].Substring(error.Location.Column - 1, written.Length));
        var semantic = Assert.Single(full.Diagnostics, d => d.Code == error.Code);
        Assert.Equal(error.Location, semantic.Location);
        Assert.Equal(error.Message, semantic.Message);
    }

    [Theory]
    [InlineData("union", false, false)]
    [InlineData("union", false, true)]
    [InlineData("union", true, false)]
    [InlineData("union", true, true)]
    [InlineData("shape", false, false)]
    [InlineData("shape", false, true)]
    [InlineData("shape", true, false)]
    [InlineData("shape", true, true)]
    [InlineData("entity", false, false)]
    [InlineData("entity", false, true)]
    [InlineData("entity", true, false)]
    [InlineData("entity", true, true)]
    public void ForallPayloads_StillTypeAndDiscloseNestedCalls(string kind, bool receiver, bool hidden)
    {
        var expression = receiver ? "n.Keep()" : "Keep(n)";
        var source = Sources(kind, true, "local", true).Single().Replace(", n) ==", ", " + expression + ") ==", StringComparison.Ordinal)
            + "\npure Keep(pin: " + (hidden ? "@Secret " : "") + "Integer): Integer verify \"own\" { (0) == 0 } { return pin; }";
        var (direct, full) = AnalyzeBoth([source]);
        Assert.Empty(direct);
        Assert.Empty(full.Diagnostics);
        var module = TrulicParser.Parse(source);
        var doc = DocSystemBuilder.Build([module], full).System.Modules.Single();
        var graph = kind == "union" ? doc.Unions.Single().TransitionGraph!
            : kind == "shape" ? doc.Shapes.Single().TransitionGraph! : doc.Entities.Single().TransitionGraph!;
        var row = Assert.Single(Assert.Single(graph.ForallClaims).Assertions);
        var subject = kind == "union" ? "Door.Open" : "Seat { " + (kind == "entity" ? "Id: 1, " : "") + "Status: Door.Open, N: 0 }";
        var shown = receiver ? (hidden ? "[redacted]" : "n") + ".Keep()" : "Keep(" + (hidden ? "[redacted]" : "n") + ")";
        Assert.Equal(new DocValue.Shown("Take(" + subject + ", " + shown + ")", kind == "union" ? "Door" : "Seat"), Assert.Single(row.Inputs).Value);
        Assert.Null(row.Taken);
    }
}
