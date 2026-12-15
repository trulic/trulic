using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Benchmarks;

/// <summary>Parse, analyze and emit two existing fixtures with executable roots wider than three bindings.</summary>
[MemoryDiagnoser]
[ShortRunJob]
public class BindingPipelineBenchmarks
{
    private const string ParserPath = "src/Trulic.Compiler.Tests/CodeGen/Snapshots/parser.trulic";
    private const string OrdersPath = "examples/Orders.trulic";
    private string _parser = null!;
    private string _orders = null!;

    [GlobalSetup]
    public void Setup()
    {
        _parser = Read("binding-pipeline-corpus", "parser.trulic");
        _orders = Read("examples", "Orders.trulic");
        var parserAnalyzed = Analyze(_parser);
        var parser = parserAnalyzed.Modules.Single();
        var parserHir = parserAnalyzed.Hir.Single();
        var basket = parserHir.DeclarationsOf<BoundShapeDecl>().Single(shape => shape.Name == "Basket");
        if (parser.Name != "Snapshot.Parsers" || parserHir.Imports.Length != 0 || basket.Checks.Length != 2
            || !basket.Fields.Select(field => field.Name).SequenceEqual(
                ["Owner", "Lines", "Labels", "Note", "Pay", "PlacedAt", "Count", "Capacity"], StringComparer.Ordinal))
            throw new InvalidOperationException("Parser snapshot binding population changed.");
        AssertRoots(parser, basket, [(CodeRootKind.CheckCondition, 8, 2), (CodeRootKind.RejectionPayload, 8, 2)]);

        var ordersAnalyzed = Analyze(_orders);
        var orders = ordersAnalyzed.Modules.Single();
        var ordersHir = ordersAnalyzed.Hir.Single();
        var order = ordersHir.DeclarationsOf<BoundEntityDecl>().Single(entity => entity.Name == "Order");
        if (orders.Name != "Commerce.Orders" || ordersHir.Imports.Length != 0
            || !order.Fields.Select(field => field.Name).SequenceEqual(["Id", "Total", "DueAt", "Status"], StringComparer.Ordinal)
            || order.Transitions is not { Entries.Length: 3 } transitions
            || !transitions.Entries.Select(entry => entry.Name).SequenceEqual(["Pay", "Ship", "Cancel"], StringComparer.Ordinal)
            || !transitions.Entries[0].Parameters.Select(parameter => parameter.Name).SequenceEqual(["amount"], StringComparer.Ordinal))
            throw new InvalidOperationException("Order transition binding population changed.");
        AssertRoots(orders, order, [(CodeRootKind.CheckCondition, 5, 1), (CodeRootKind.RejectionPayload, 5, 1),
            (CodeRootKind.TransitionTarget, 5, 2), (CodeRootKind.TransitionTarget, 4, 1)]);

        AssertHints(ParseAnalyzeEmit_ParserSnapshot(),
            ["Basket.g.cs", "Code.g.cs", "Line.g.cs", "Method.g.cs", "PIIAttribute.g.cs", "__TrulicParseSupport.g.cs"]);
        AssertHints(ParseAnalyzeEmit_OrderTransitions(), ["Commerce.Orders.__TrulicVerificationManifest.g.cs",
            "Money.g.cs", "Order.g.cs", "OrderError.g.cs", "OrderStatus.g.cs", "OrdersFunctions.g.cs",
            "OrdersFunctionsFacade.g.cs", "Rate.g.cs", "__TrulicParseSupport.g.cs"]);
    }

    [Benchmark]
    public IReadOnlyList<(string HintName, string SourceText)> ParseAnalyzeEmit_ParserSnapshot() => Run(_parser, ParserPath);

    [Benchmark]
    public IReadOnlyList<(string HintName, string SourceText)> ParseAnalyzeEmit_OrderTransitions() => Run(_orders, OrdersPath);

    private static string Read(string folder, string file)
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, folder, file));
        return string.IsNullOrWhiteSpace(source)
            ? throw new InvalidOperationException("The binding pipeline fixture is empty: " + file)
            : source;
    }

    private static AnalysisResult Analyze(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        if (module is null || diagnostics.Count != 0)
            throw new InvalidOperationException("Binding pipeline parse diagnostics: " + string.Join("\n", diagnostics));
        var result = SemanticAnalyzer.Analyze([module]);
        if (result.Diagnostics.Count != 0 || result.ModuleDiagnostics.Count != 0)
            throw new InvalidOperationException("Binding pipeline analysis diagnostics: " + string.Join("\n", result.Diagnostics));
        return result;
    }

    private static IReadOnlyList<(string HintName, string SourceText)> Run(string source, string path)
    {
        var analysis = Analyze(source);
        var output = CodeGenPipeline.EmitProject(analysis.Modules, [path]).ToArray();
        if (output.Length == 0 || output.Any(file => string.IsNullOrEmpty(file.SourceText)))
            throw new InvalidOperationException("The binding pipeline emitted an empty source map.");
        return output;
    }

    private static void AssertRoots(ModuleDecl module, BoundRecordDecl declaration,
        (CodeRootKind Kind, int Width, int Count)[] expected)
    {
        var roots = CodeRootEnumerator.Enumerate(module, (DeclarationSyntax)declaration.View!).ToArray();
        if (roots.Length != expected.Sum(group => group.Count)
            || expected.Any(group => roots.Count(root => root.Kind == group.Kind
                && root.Scope.Count == group.Width && root.Types?.Count == group.Width) != group.Count))
            throw new InvalidOperationException("The complete binding root population changed.");
        var owner = ModuleAnalysis.Build(module);
        foreach (var root in roots)
        {
            var sites = HirReader.After.Collect(root, owner, static _ => true);
            if (sites.Count == 0 || sites.Any(site => site.Scope.Count != root.Scope.Count
                || site.Types.Count != root.Types!.Count || site.BoundTypes.Count != root.Types!.Count))
                throw new InvalidOperationException("An executable root lost its complete typed binding scope.");
        }
    }

    private static void AssertHints(IReadOnlyList<(string HintName, string SourceText)> output, string[] expected)
    {
        if (!output.Select(file => file.HintName).Order(StringComparer.Ordinal)
                .SequenceEqual(expected.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            throw new InvalidOperationException(
                "The complete binding pipeline generated-file population changed: "
                + string.Join(", ", output.Select(file => file.HintName).Order(StringComparer.Ordinal)));
    }
}
