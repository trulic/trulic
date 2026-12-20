using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Internal;
using Xunit;
using Xunit.Abstractions;

namespace Trulic.Verification.Tests.CoreEvaluation;

/// <summary>The Core-IR evaluator against the emitted C#: every verify row of a corpus runs on both, and each row the
/// evaluator runs gives the evidence the emitted C# gives, field by field.</summary>
public sealed class CoreEvaluatorDifferentialTests(ITestOutputHelper output)
{
    [Fact]
    public void ListLookupAgreesAtBothBounds()
    {
        const string source = """
            module Test.Lookup
            pure Read(xs: List<Integer>, i: Integer): Option<Integer> {
              return xs.get(i)

              verify "bounds" {
                ([], 0) == None
                ([10, 20], -1) == None
                ([10, 20], 0) == Some(10)
                ([10, 20], 1) == Some(20)
                ([10, 20], 2) == None
              }
            }
            """;
        var (modules, paths) = Analyze([("Lookup.trulic", source)]);
        var comparison = CoreEvaluatorParity.Compare(modules, paths, config: null);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.Empty(comparison.Refusals);
        Assert.Empty(comparison.Mismatches);
        Assert.Equal(5, comparison.Compared);
    }

    /// <summary>The repository's own project: its examples, patterns and every dogfooded module.</summary>
    [Fact]
    public void RepositoryProject_EvaluatorEvidenceMatchesEmittedCSharp()
    {
        // The repository is a workspace (ADR-0050): each member with its own settings.
        var workspace = TrulicRoot.Open(Path.Combine(RecordedProjectMetadata.RepositoryRoot, "trulic.json"));
        Assert.True(workspace.IsWorkspace && workspace.Members.Count > 0);
        var compared = workspace.Members.Sum(member => AssertParity(member.ConfigPath, requireRows: false));
        Assert.True(compared > 0, "the evaluator ran no row of the corpus");
    }

    /// <summary>The adopter fixture's domain project.</summary>
    [Fact]
    public void AdopterProject_EvaluatorEvidenceMatchesEmittedCSharp() =>
        AssertParity(Path.Combine(RecordedProjectMetadata.RepositoryRoot, "src", "Trulic.Testing.Tests", "Adopter", "Domain", "trulic.json"));

    private int AssertParity(string configPath, bool requireRows = true)
    {
        var root = TrulicRoot.Open(configPath);
        Assert.False(root.HasErrors, string.Join(Environment.NewLine, root.Diagnostics.Select(d => d.Message)));
        var (modules, paths) = Analyze(root.Sources.Select(path => (path, File.ReadAllText(path))).ToList());
        var comparison = CoreEvaluatorParity.Compare(modules, paths, root.Config);
        output.WriteLine(comparison.Report);
        if (Environment.GetEnvironmentVariable("TRULIC_PARITY_REPORT") is { Length: > 0 } reportPath)
            File.AppendAllText(reportPath, configPath + Environment.NewLine + comparison.Report);
        Assert.True(comparison.Ran, comparison.Report);
        Assert.True(comparison.Mismatches.Count == 0, comparison.Report);
        Assert.True(!requireRows || comparison.Compared > 0, "the evaluator ran no row of the corpus");
        return comparison.Compared;
    }

    internal static (List<ParsedModule> Modules, List<string> Paths) Analyze(IReadOnlyList<(string Path, string Source)> files)
    {
        var modules = new List<ParsedModule>();
        var paths = new List<string>();
        foreach (var (path, source) in files)
        {
            var (module, parseDiagnostics) = TrulicParser.TryParse(source);
            Assert.NotNull(module);
            Assert.DoesNotContain(parseDiagnostics, d => d.Severity == DiagnosticSeverity.Error);
            modules.Add(module!);
            paths.Add(path);
        }
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return (analysis.Modules.ToList(), paths);
    }
}
