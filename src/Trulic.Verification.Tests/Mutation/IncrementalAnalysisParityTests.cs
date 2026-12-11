using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.Mutation;

/// <summary>The incremental analysis of a mutation variant against the full analysis of the same variant, over every
/// variant the generator makes of a corpus: both report the same diagnostics.</summary>
public sealed class IncrementalAnalysisParityTests(ITestOutputHelper output)
{
    [Fact]
    public void EveryVariantOfTheRepositoryProject_GetsTheDiagnosticsOfAFullAnalysis()
    {
        var parity = Compare(Path.Combine(RecordedProjectMetadata.RepositoryRoot, "trulic.json"));
        output.WriteLine(parity.Report);
        Assert.True(parity.Mismatches.Count == 0, parity.Report);
        Assert.True(parity.Incremental > parity.Full, parity.Report);
    }

    /// <summary>How the incremental analyses of a corpus's variants compare with their full analyses.</summary>
    internal sealed record Parity(int Incremental, int Full, IReadOnlyDictionary<string, int> FullBecause, IReadOnlyList<string> Mismatches)
    {
        public string Report =>
            $"variants: {Incremental} analyzed incrementally, {Full} in full, {Mismatches.Count} mismatched{Environment.NewLine}"
            + string.Join(Environment.NewLine, FullBecause.OrderByDescending(pair => pair.Value).Select(pair => $"  in full {pair.Value}: {pair.Key}"))
            + Environment.NewLine
            + string.Join(Environment.NewLine, Mismatches.Take(20));
    }

    internal static Parity Compare(string configPath)
    {
        var root = TrulicRoot.Open(configPath);
        Assert.False(root.HasErrors, string.Join(Environment.NewLine, root.Diagnostics.Select(d => d.Message)));
        var paths = root.Sources.ToList();
        var absolute = paths.Select(Path.GetFullPath).ToList();
        var parsed = paths.Select(path => TrulicParser.TryParse(File.ReadAllText(path)).Module!).ToList();
        var configDirectory = Path.GetDirectoryName(Path.GetFullPath(configPath));
        var analysis = SemanticAnalyzer.Analyze(parsed, root.Config, absolute, configDirectory);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var modules = analysis.Modules.ToList();
        var config = MutationRunner.VariantAnalysisConfig(root.Config);
        var hostNames = MutationScope.HostNamesOf(modules, paths);

        var scopes = new ConcurrentDictionary<string, Lazy<IncrementalAnalysis>>(StringComparer.Ordinal);
        var work = new List<(MutationScope Scope, int ModuleIndex, MutationVariant Variant)>();
        for (var m = 0; m < modules.Count; m++)
        {
            var scope = MutationScope.Of(modules, paths, absolute, configDirectory, m, hostNames);
            foreach (var variant in MutationVariantGenerator.Generate(modules[m], modules))
                work.Add((scope, m, variant));
        }

        var incremental = 0;
        var full = 0;
        var fullBecause = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var mismatches = new ConcurrentBag<string>();
        Parallel.ForEach(work, item =>
        {
            var (scope, m, variant) = item;
            var local = scope.Indices.ToList().IndexOf(m);
            var analyses = scopes.GetOrAdd(scope.Key, _ => new Lazy<IncrementalAnalysis>(
                () => IncrementalAnalysis.Of(scope.Modules, config, scope.AbsolutePaths, scope.ConfigDirectory))).Value;
            var changed = analyses.Analyze(local, variant.Module, out var because);
            if (changed is null)
            {
                System.Threading.Interlocked.Increment(ref full);
                fullBecause.AddOrUpdate(because ?? "(none)", 1, (_, count) => count + 1);
                return;
            }
            System.Threading.Interlocked.Increment(ref incremental);
            var expected = SemanticAnalyzer.AnalyzeForMutation(
                scope.Substitute(m, variant.Module), config, scope.AbsolutePaths, scope.ConfigDirectory).Diagnostics;
            var missing = Keys(expected).ToList();
            var extra = new List<string>();
            foreach (var key in Keys(changed.Diagnostics))
            {
                if (!missing.Remove(key))
                    extra.Add(key);
            }
            if (missing.Count > 0 || extra.Count > 0)
            {
                mismatches.Add(
                    $"{variant.TargetFqn} {variant.Op} at {variant.Location.Line}:{variant.Location.Column}: "
                    + $"full only [{string.Join("; ", missing)}], incremental only [{string.Join("; ", extra)}]");
            }
        });
        return new Parity(incremental, full, fullBecause, mismatches.Order(StringComparer.Ordinal).ToList());
    }

    private static IEnumerable<string> Keys(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics.Select(d => $"{d.Code} {d.Severity} {d.Location.Line}:{d.Location.Column} {d.Message}");
}
