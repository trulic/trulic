using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

/// <summary>Rejects an <c>example</c> whose value reads itself, directly or through other examples
/// (<c>TRULIC2231</c>). An import cycle is an error of its own, so each cycle is inside one module.</summary>
internal static class ExampleCycleAnalyzer
{
    internal static IEnumerable<Diagnostic> Analyze(BoundModule hir)
    {
        var examples = hir.DeclarationsOf<BoundRecordDecl>()
            .SelectMany(record => record.Examples.Select(example => (Name: (Owner: record.Name, Example: example.Name), Declaration: example)))
            .ToList();
        var reads = examples
            .GroupBy(example => example.Name)
            .ToDictionary(same => same.Key, same => same
                .SelectMany(example => example.Declaration.Fields)
                .SelectMany(field => HirWalk.DescendantsAndSelf(field.Value))
                .Select(node => ReadBy(node, hir))
                .OfType<(string Owner, string Example)>()
                .Distinct()
                .ToList());
        foreach (var (name, declaration) in examples)
            if (ReadCycles.Through(name, read => reads.TryGetValue(read, out var next) ? next : []) is { } cycle)
                yield return new Diagnostic(
                    DiagnosticCodes.ExampleCycle,
                    $"Example '{Spell(name)}' reads itself: {string.Join(" → ", cycle.Select(Spell))}",
                    DiagnosticSeverity.Error, declaration.Location)
                {
                    Help = "an example's value cannot depend on itself; build one of them from values that do not read it",
                };
    }

    private static string Spell((string Owner, string Example) name) => $"{name.Owner}.{name.Example}";

    private static (string Owner, string Example)? ReadBy(BoundNode node, BoundModule hir) =>
        ExampleIsolationAnalyzer.ExampleReadBy(node, hir) is ({ } owner, var name)
        && hir.Analysis.ResolvedDeclarationOf(owner) is { } declaration
        && declaration.ModuleName == hir.Name
            ? (declaration.Name, name)
            : null;
}
