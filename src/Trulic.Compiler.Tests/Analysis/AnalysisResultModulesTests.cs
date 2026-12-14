using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The analysis hands back the modules its caller passed. It folds each decorating block into the block it decorates
/// to type it, and keeps that view to itself (<see cref="AnalysisResult.Expanded"/>), so a reader of
/// <see cref="AnalysisResult.Modules"/> reads the program as written.
/// </summary>
public class AnalysisResultModulesTests
{
    [Fact]
    public void TheModules_AreTheOnesTheCallerPassed_OverTheCorpus()
    {
        var failures = new List<string>();
        var folded = 0;
        foreach (var (name, modules) in Programs())
        {
            var result = SemanticAnalyzer.Analyze(modules);
            if (result.Modules.Count != modules.Count
                || result.Modules.Where((module, i) => !ReferenceEquals(module, modules[i])).Any())
                failures.Add(name);
            if (result.Expanded is { } expanded && !ReferenceEquals(expanded, result.Modules))
                folded++;
        }

        Assert.True(failures.Count == 0, $"{failures.Count} programs analysed to other modules:\n" + string.Join("\n", failures.Take(30)));
        Assert.True(folded > 0, "no program of the corpus has a decorating block");
    }

    [Fact]
    public void TheAnalysesOfTheModules_AnswerForTheModulesAsWritten()
    {
        var module = TrulicParser.Parse("""
            module Probe.Decorated

            union OrderStatus {
              Draft
              Paid

              transitions {
                init Draft
                Pay {
                  Draft => Paid
                }
              }
            }

            shape Order {
              Status: OrderStatus
              Total: Integer

              transitions on Status {
              }
            }
            """);
        var result = SemanticAnalyzer.Analyze([module]);

        Assert.Same(module, Assert.Single(result.Modules));
        var expanded = Assert.Single(result.Expanded!);
        Assert.NotSame(module, expanded);
        Assert.Same(result.Analyses!.For(expanded), result.Analyses.For(module));
    }

    // The valid modules of the corpus: the files of one folder as one program, and each documentation snippet alone.
    private static IEnumerable<(string Name, IReadOnlyList<ModuleDecl> Modules)> Programs()
    {
        var parsed = SyntaxTreeTests.Corpus()
            .Select(entry => (entry.Name, Module: SourceModule.TryParse(entry.Source).Module?.Module))
            .Where(entry => entry.Module is not null)
            .ToList();
        foreach (var program in parsed.GroupBy(entry => entry.Name.Contains('#', StringComparison.Ordinal)
                     ? entry.Name
                     : Path.GetDirectoryName(entry.Name) ?? ""))
            foreach (var named in program.GroupBy(entry => entry.Module!.Name)
                         .SelectMany(group => group.Select((entry, index) => (entry, index))).GroupBy(pair => pair.index))
                yield return (program.Key, named.Select(pair => pair.entry.Module!).ToList());
    }
}
