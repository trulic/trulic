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

    /// <summary>A function that raises a kind only at its entry, through an alias parameter, does not hand that kind on
    /// to its callers, and only its body shows which kinds those are. A change to such a function, or to a caller in its
    /// module, changes what another function's analysis reports. A module over the complexity ceiling loses those
    /// warnings when a change gives it an error.</summary>
    internal const string EntryFixture = """
        module Probe.Entry

        error NumError {
          NonPositive
          TooBig
        }

        type Positive: Integer
          check value > 0 rejects NumError.NonPositive
          verify "positive" {
            (1) == 1
            (0) rejects NumError.NonPositive
          }

        pure One(): Positive
          verify "one" {
            () == 1
          }
        {
          return 1;
        }

        pure Hundred(): Positive
          verify "hundred" {
            () == 100
          }
        {
          return 100;
        }

        pure Callee(p: Positive): Integer
          rejects NumError
          check p < 100 rejects NumError.TooBig
          verify "bounded" {
            (5) == 5
            (200) rejects NumError.TooBig
          }
        {
          return p;
        }

        pure Caller(x: Integer, big: Boolean): Integer
          rejects NumError
          check x >= 0 rejects NumError.NonPositive
          verify "calls" {
            (5, false) == 1
            (-1, false) rejects NumError.NonPositive
            (5, true) rejects NumError.TooBig
          }
        {
          if (big) {
            return Callee(Hundred());
          }
          return Callee(One());
        }

        pure Flagged(p: Positive, flag: Boolean): Integer
          rejects NumError
          check !flag || p > 1 rejects NumError.NonPositive
          check p < 100 rejects NumError.TooBig
          verify "flagged" {
            (5, true) == 5
            (1, true) rejects NumError.NonPositive
            (200, false) rejects NumError.TooBig
          }
        {
          return p;
        }

        pure Relies(flag: Boolean): Integer
          rejects NumError
          verify "relies" {
            (true) rejects NumError.NonPositive
            (false) == 1
          }
        {
          return Flagged(One(), flag);
        }

        """;

    /// <summary>Two functions over the complexity ceiling of 1, in a module a change to one body is analyzed
    /// incrementally in.</summary>
    internal const string CeilingFixture = """
        module Probe.Steps

        pure Branchy(a: Integer, b: Integer): Integer
          verify "branches" {
            (a: 1, b: 2) == 3
            (a: -1, b: 2) == 2
            (a: 1, b: -2) == 1
          }
        {
          if (a < 0) {
            return b;
          }
          if (b < 0) {
            return a;
          }
          return a + b;
        }

        pure Steps(a: Integer): Integer
          verify "steps" {
            (1) == 1
            (-1) == 0
          }
        {
          if (a < 0) {
            return 0;
          }
          return a;
        }
        """;

    [Fact]
    public void EveryVariantOfAFixtureOfEntryRejectionsAndAComplexityCeiling_GetsTheDiagnosticsOfAFullAnalysis()
    {
        var directory = Directory.CreateTempSubdirectory("trulic-incremental-parity-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "trulic.json"), """{ "complexity": { "max": 1 } }""");
            File.WriteAllText(Path.Combine(directory.FullName, "Entry.trulic"), EntryFixture);
            File.WriteAllText(Path.Combine(directory.FullName, "Ceiling.trulic"), CeilingFixture);
            var parity = Compare(Path.Combine(directory.FullName, "trulic.json"));
            output.WriteLine(parity.Report);
            Assert.True(parity.Mismatches.Count == 0, parity.Report);
            Assert.True(parity.FullBecause.ContainsKey("Probe.Entry.Callee raises a kind at its entry"), parity.Report);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>No variant the generator makes gives a module an error below TRULIC3000, which turns off the
    /// complexity ceiling for the module, so this change is written by hand: one body that does not type-check.</summary>
    [Fact]
    public void AChangeThatGivesItsModuleAnError_DropsTheModulesComplexityWarnings_AsAFullAnalysisDoes()
    {
        var directory = Directory.CreateTempSubdirectory("trulic-incremental-ceiling-");
        try
        {
            var configPath = Path.Combine(directory.FullName, "trulic.json");
            File.WriteAllText(configPath, """{ "complexity": { "max": 1 } }""");
            File.WriteAllText(Path.Combine(directory.FullName, "Ceiling.trulic"), CeilingFixture);
            var root = TrulicRoot.Open(configPath);
            var paths = root.Sources.ToList();
            var absolute = paths.Select(Path.GetFullPath).ToList();
            var parsed = paths.Select(path => TrulicParser.TryParse(File.ReadAllText(path)).Module!).ToList();
            var modules = SemanticAnalyzer.Analyze(parsed, root.Config, absolute, directory.FullName).Modules.ToList();
            var config = MutationRunner.VariantAnalysisConfig(root.Config);
            var written = modules[0];
            var index = written.Declarations.ToList().FindIndex(d => d is FunctionDecl { Name: "Branchy" });
            var broken = TrulicParser.TryParse(CeilingFixture.Replace("return a + b;", "return true;", StringComparison.Ordinal)).Module!
                .Declarations.OfType<FunctionDecl>().Single(f => f.Name == "Branchy");
            var declarations = written.Declarations.ToList();
            declarations[index] = ((FunctionDecl)declarations[index]) with { Body = broken.Body };
            var variant = written with { Declarations = declarations };

            var changed = IncrementalAnalysis.Of(modules, config, absolute, directory.FullName).Analyze(0, variant, out var because);
            Assert.True(changed is not null, because);
            var expected = SemanticAnalyzer.AnalyzeForMutation([variant], config, absolute, directory.FullName).Diagnostics;
            Assert.Contains(expected, d => d.Severity == DiagnosticSeverity.Error && string.CompareOrdinal(d.Code, "TRULIC3000") < 0);
            Assert.Equal(Keys(expected).Order(StringComparer.Ordinal), Keys(changed!.Diagnostics).Order(StringComparer.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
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
        Assert.True(!analysis.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error),
            string.Join(Environment.NewLine, analysis.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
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
