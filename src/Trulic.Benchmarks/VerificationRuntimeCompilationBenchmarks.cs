using System.Runtime.Loader;
using BenchmarkDotNet.Attributes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Verification;
using Trulic.Verification.Internal;

namespace Trulic.Benchmarks;

public partial class VerificationRuntimeBenchmarks
{
    private SyntaxTree[] _phaseTrees = null!;
    private byte[] _phaseImage = null!;
    private static readonly string[] CompilationPhaseHints =
        ["Bench.Fifty.__TrulicVerificationManifest.g.cs", "FiftyFunctions.g.cs"];

    private void SetupCompilationPhases()
    {
        _phaseTrees = Phase_ParseCSharp();
        AssertCompilationPhaseInputs(_fiftySources, _phaseTrees);
        _phaseImage = Phase_BindAndEmit();
        AssertCompilationPhaseDiscovery(Phase_LoadAndDiscover());

        RequireCompilationPhaseRejection(() => AssertCompilationPhaseInputs(_fiftySources.Take(1).ToArray(), _phaseTrees),
            "a missing source");
        RequireCompilationPhaseRejection(() => AssertCompilationPhaseInputs(_fiftySources, _phaseTrees.Take(1).ToArray()),
            "a missing syntax tree");
        var stale = _phaseTrees.ToArray();
        stale[0] = CSharpSyntaxTree.ParseText("public class Stale {}", path: stale[0].FilePath);
        RequireCompilationPhaseRejection(() => AssertCompilationPhaseInputs(_fiftySources, stale), "stale syntax text");
        var malformed = _fiftySources.Select(source =>
            (source.HintName, SourceText: source.HintName == "FiftyFunctions.g.cs" ? "public class {" : source.SourceText)).ToArray();
        var malformedTrees = ParseCompilationPhaseSources(malformed);
        RequireCompilationPhaseRejection(() => AssertCompilationPhaseInputs(malformed, malformedTrees), "malformed syntax");
        RequireCompilationPhaseRejection(() => EmitCompilationPhaseTrees(
            [CSharpSyntaxTree.ParseText("public class Broken { public int Value => \"wrong\"; }")]),
            "a failed compilation");
        var withoutManifest = EmitCompilationPhaseTrees(_phaseTrees.Where(tree => tree.FilePath == "FiftyFunctions.g.cs"));
        RequireCompilationPhaseRejection(() => AssertCompilationPhaseDiscovery(LoadCompilationPhaseImage(withoutManifest)),
            "a missing verification manifest");
    }

    /// <summary>Parses the two emitted files into fresh trees; excludes binding, emission, and loading.</summary>
    [Benchmark(Description = "Phase: ParseText, fifty-row emitted sources")]
    public SyntaxTree[] Phase_ParseCSharp() => ParseCompilationPhaseSources(_fiftySources);

    /// <summary>
    /// Uses pre-parsed trees and the production reference template, with a fresh compilation and PE stream per invocation.
    /// </summary>
    [Benchmark(Description = "Phase: fresh bind + Emit, pre-parsed fifty-row sources")]
    public byte[] Phase_BindAndEmit() => EmitCompilationPhaseTrees(_phaseTrees);

    /// <summary>Loads a frozen PE into a fresh collectible context, discovers its manifest, and requests unload.</summary>
    [Benchmark(Description = "Phase: collectible load + discovery, frozen fifty-row PE")]
    public ManifestDiscovery Phase_LoadAndDiscover() => LoadCompilationPhaseImage(_phaseImage);

    private static SyntaxTree[] ParseCompilationPhaseSources(
        IEnumerable<(string HintName, string SourceText)> sources) => sources
        .Select(source => CSharpSyntaxTree.ParseText(source.SourceText, path: source.HintName)).ToArray();

    private static void AssertCompilationPhaseInputs(IReadOnlyList<(string HintName, string SourceText)> sources,
        IReadOnlyList<SyntaxTree> trees)
    {
        if (sources.Count != CompilationPhaseHints.Length || trees.Count != CompilationPhaseHints.Length ||
            !sources.Select(source => source.HintName).Order(StringComparer.Ordinal).SequenceEqual(CompilationPhaseHints) ||
            !trees.Select(tree => tree.FilePath).Order(StringComparer.Ordinal).SequenceEqual(CompilationPhaseHints))
            throw new InvalidOperationException("Compilation phase lost a named source or syntax tree.");
        foreach (var source in sources)
        {
            var tree = trees.Single(tree => tree.FilePath == source.HintName);
            if (tree.ToString() != source.SourceText || tree.GetDiagnostics().Any())
                throw new InvalidOperationException("Compilation phase changes source text or accepts malformed syntax.");
        }
    }

    private byte[] EmitCompilationPhaseTrees(IEnumerable<SyntaxTree> trees)
    {
        var compilation = VerificationPipeline.CreateCompilation(trees, _references);
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        if (!result.Success)
            throw new InvalidOperationException("Compilation phase rejects emitted C#: " + string.Join("\n",
                result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        return stream.ToArray();
    }

    private static ManifestDiscovery LoadCompilationPhaseImage(byte[] image)
    {
        var context = new AssemblyLoadContext("CompilationPhase_" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image, writable: false);
            return ManifestLoader.Discover(context.LoadFromStream(stream));
        }
        finally
        {
            context.Unload();
        }
    }

    private void AssertCompilationPhaseDiscovery(ManifestDiscovery discovery)
    {
        if (discovery.Entries.Count != 50 || discovery.Descriptors.Count != 0 || discovery.Problems.Count != 0)
            throw new InvalidOperationException("Compilation phase loses rows or adds unexpected manifest records.");
        AssertRowPopulation(discovery.Entries.Select(entry => (entry.Name, entry.TargetFunction, entry.SourceFile)),
            FiftyRows, "compilation phase discovery");
        AssertVerified(new VerifyRun([], VerificationExecutor.Run(discovery.Entries)),
            "compilation phase execution", FiftyRows, requireOnlyVerifyRows: true);
    }

    private static void RequireCompilationPhaseRejection(Action assertion, string defect)
    {
        try { assertion(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException($"Compilation phase guard accepts {defect}.");
    }
}
