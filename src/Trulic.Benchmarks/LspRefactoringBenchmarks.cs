using BenchmarkDotNet.Attributes;
using Trulic.Lsp;
using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;

namespace Trulic.Benchmarks;

/// <summary>
/// Benchmarks for the refactoring suite's symbol graph and engines over a
/// synthetic 200-module workspace: one core module defining shared types and
/// 199 consumer modules importing and referencing them. Covers the cold path
/// (document change -> reanalysis -> graph rebuild) and the warm paths
/// (cached-graph queries: references, rename, prepare-rename).
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class LspRefactoringBenchmarks
{
    private const int ModuleCount = 200;

    private string _rootDir = null!;
    private TrulicWorkspace _workspace = null!;
    private string _consumerUri = null!;
    private string _coreUri = null!;
    private string _coreContent = null!;

    [GlobalSetup]
    public void Setup()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "trulic-refactor-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_rootDir);

        // Core module: the shared types every consumer references
        _coreContent = """
            module Bench.Core

            type Money: Rational

            shape Item {
              Price: Money
              Count: Integer
            }

            pure Discount(amount: Money, rate: Decimal): Money
            {
              return amount * rate
            }
            """;
        File.WriteAllText(Path.Combine(_rootDir, "Core.trulic"), _coreContent);

        // Consumer modules importing from the core
        for (var i = 1; i < ModuleCount; i++)
        {
            var consumer = $$"""
                module Bench.Consumer{{i}}

                import Bench.Core { Money, Item, Discount }

                shape Cart{{i}} {
                  Total: Money
                  First: Item
                }

                pure Checkout{{i}}(cart: Cart{{i}}): Money
                {
                  return Discount(cart.Total, 0.1)
                }
                """;
            File.WriteAllText(Path.Combine(_rootDir, $"Consumer{i}.trulic"), consumer);
        }

        _workspace = new TrulicWorkspace();
        _workspace.InitializeRoot(_rootDir);
        _coreUri = _workspace.GetUriForModule("Bench.Core")!;

        _consumerUri = _workspace.GetUriForModule("Bench.Consumer1")!;
        if (SignatureAtCall() is not SignatureHelpResult { ActiveParameter: 1, Label: "Discount(amount: Money, rate: Decimal): Money" }
            || !CompletionAtCall().Any(item => item.Label == "rate:"))
            throw new InvalidOperationException("The call must resolve the imported Discount and offer its second parameter.");

        // Prime the graph cache so warm benchmarks measure queries, not builds
        _workspace.GetSymbolGraph();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_rootDir))
            Directory.Delete(_rootDir, recursive: true);
    }

    [Benchmark(Description = "Completion at an imported call in 200 modules")]
    public IReadOnlyList<CompletionItem> CompletionAtCall() =>
        CompletionProvider.GetCompletions(_workspace, _consumerUri, 12, 31);

    [Benchmark(Description = "Signature help at an imported call in 200 modules")]
    public object? SignatureAtCall() =>
        SignatureHelpProvider.GetSignatureHelp(_workspace, _consumerUri, 12, 31, CancellationToken.None);

    [Benchmark(Description = "SymbolGraph cold: edit core module + rebuild graph")]
    public SymbolGraph SymbolGraph_ColdRebuildAfterEdit()
    {
        // UpdateDocument invalidates the graph and re-runs cross-module analysis;
        // GetSymbolGraph then rebuilds from scratch
        _workspace.UpdateDocument(_coreUri, _coreContent);
        return _workspace.GetSymbolGraph();
    }

    [Benchmark(Description = "References warm: widely-used type across 200 modules")]
    public int References_WidelyUsedType()
    {
        // "Money" definition is at line 3, col 6 of the core module
        var results = ReferencesResolver.Resolve(_workspace, _coreUri, 3, 7, includeDeclaration: true);
        return results.Count;
    }

    [Benchmark(Description = "trulic/references warm: kind-grouped query")]
    public int References_WithKinds()
    {
        var result = ReferencesResolver.ResolveWithKinds(_workspace, _coreUri, 3, 7);
        return result?.References.Count ?? 0;
    }

    [Benchmark(Description = "Rename warm: type referenced in every module")]
    public int Rename_WidelyUsedType()
    {
        var outcome = RenameEngine.Rename(_workspace, _coreUri, 3, 7, "Cash");
        return outcome.Edits?.Count ?? 0;
    }

    [Benchmark(Description = "PrepareRename warm: refusal path (built-in type)")]
    public bool PrepareRename_BuiltInRefusal()
    {
        // "Rational" on line 3 is a built-in: exercises the refusal path
        var outcome = RenameEngine.PrepareRename(_workspace, _coreUri, 3, 14);
        return outcome.Refusal is not null;
    }

    [Benchmark(Description = "Move warm: dependency analysis + import rewrite plan")]
    public int Move_ShapeAcrossModules()
    {
        // Move the Item shape from the core module into Consumer1
        var outcome = MoveEngine.Move(_workspace, _coreUri, 5, 8, "Bench.Consumer1");
        return outcome.Edits?.Count ?? 0;
    }
}
