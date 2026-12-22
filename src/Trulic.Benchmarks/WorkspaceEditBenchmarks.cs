using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Trulic.Compiler.Diagnostics;
using Trulic.Lsp;

namespace Trulic.Benchmarks;

/// <summary>
/// Editor cost of a single function-body edit in a connected project of <see cref="Modules"/> modules:
/// parse the edited file, re-analyze the workspace, and prepare diagnostics. Measures both a leaf module
/// imported by nothing and a root module imported by every other module.
/// </summary>
[MemoryDiagnoser]
public class WorkspaceEditBenchmarks
{
    private const string Leaf = "file:///project/leaf.trulic";
    private const string Root = "file:///project/root.trulic";

    private TrulicWorkspace _workspace = null!;
    private int _edit;

    [Params(16, 64)]
    public int Modules { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _workspace = new TrulicWorkspace();
        _workspace.OpenDocument(Root, Source("Bench.Root", 0));
        _workspace.OpenDocument(Leaf, Source("Bench.Leaf", 0));
        for (var i = 0; i < Modules - 2; i++)
            _workspace.OpenDocument(
                string.Create(CultureInfo.InvariantCulture, $"file:///project/m{i}.trulic"),
                Source(string.Create(CultureInfo.InvariantCulture, $"Bench.M{i}"), i));
        var errors = _workspace.GetDiagnostics(Leaf).Concat(_workspace.GetDiagnostics(Root))
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException($"The fixture has an error: {errors[0]}");
    }

    [Benchmark(Description = "Edit a body in a module that no module imports")]
    public void EditALeaf() => _workspace.UpdateDocument(Leaf, Source("Bench.Leaf", ++_edit));

    [Benchmark(Description = "Edit a body in a module that every module imports")]
    public void EditTheRoot() => _workspace.UpdateDocument(Root, Source("Bench.Root", ++_edit));

    private static string Source(string name, int edit)
    {
        var text = new StringBuilder().Append("module ").Append(name).Append("\n\n");
        var isRoot = name == "Bench.Root";
        var function = isRoot ? "Shared" : "Step";
        if (!isRoot)
            text.Append("import Bench.Root { Shared0 }\n\n");
        for (var i = 0; i < 20; i++)
            text.Append(CultureInfo.InvariantCulture, $$"""
                pure {{function}}{{i}}(total: Integer, limit: Integer): Integer {
                  let raised = total + {{(i == 0 ? edit : i)}}{{(!isRoot && i == 1 ? " + Shared0(total, limit)" : "")}}
                  if (raised > limit) { return limit }
                  return raised

                  verify "stops at the limit" {
                    (total: 100000000, limit: 10) == 10
                  }
                }


                """);
        return text.ToString();
    }
}
