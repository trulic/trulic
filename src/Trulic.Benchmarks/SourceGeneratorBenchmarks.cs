using System.Text;
using BenchmarkDotNet.Attributes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Trulic.SourceGenerator;

namespace Trulic.Benchmarks;

/// <summary>
/// Build- and IDE-time benchmarks for <see cref="TrulicGenerator"/>, the
/// <c>IIncrementalGenerator</c> that compiles <c>.trulic</c> files to C#
/// during the build (#234). This is the DX-critical path on larger projects:
/// every keystroke in an editor re-runs the generator over the project's
/// AdditionalFiles, so its cold cost and — more importantly — its incremental
/// re-run cost after a single-file edit determine editor responsiveness.
///
/// <list type="bullet">
///   <item><c>Cold_*</c> — full generation from a fresh driver (the build /
///   first-open cost), at two project sizes.</item>
///   <item><c>IncrementalEdit_*</c> — one <c>.trulic</c> file edited against a
///   warm driver: the per-keystroke cost. The delta from <c>Cold</c> shows how
///   much Roslyn's incremental caching (parse of unchanged files) actually
///   saves; the residual is the analyze-all + emit the generator runs in
///   <c>RegisterSourceOutput</c> over the whole module set.</item>
/// </list>
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class SourceGeneratorBenchmarks
{
    private CSharpCompilation _compilation = null!;
    private AdditionalText[] _texts10 = null!;
    private AdditionalText[] _texts50 = null!;

    private GeneratorDriver _warmDriver50 = null!;
    private AdditionalText _editTarget = null!;
    private AdditionalText _editedText = null!;

    [GlobalSetup]
    public void Setup()
    {
        // The generator never inspects the C# compilation (it reads only
        // AdditionalTexts), so a minimal compilation with the core reference
        // is enough to drive it.
        _compilation = CSharpCompilation.Create(
            "Trulic.Bench.Generated",
            syntaxTrees: null,
            references: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        _texts10 = BuildCorpus(10);
        _texts50 = BuildCorpus(50);

        // Warm driver for the incremental benchmark: run once so Roslyn's
        // per-file parse cache is populated; each measured iteration then edits
        // one file against this warm state.
        _warmDriver50 = CSharpGeneratorDriver
            .Create(new TrulicGenerator().AsSourceGenerator())
            .AddAdditionalTexts([.. _texts50])
            .RunGenerators(_compilation);

        // The edit: replace the body of one module's function. A content change
        // invalidates exactly that file's parse; everything else stays cached.
        var editIndex = _texts50.Length / 2;
        _editTarget = _texts50[editIndex];
        _editedText = new InMemoryAdditionalText(_editTarget.Path,
            ModuleSource(editIndex, edited: true));

        // Fail loudly (CI smoke gate) if the corpus errors or emits nothing —
        // a generator that bailed on a diagnostic would measure the early-out,
        // not real codegen.
        AssertGenerated(CSharpGeneratorDriver
            .Create(new TrulicGenerator().AsSourceGenerator())
            .AddAdditionalTexts([.. _texts10])
            .RunGenerators(_compilation));
        AssertGenerated(_warmDriver50);
    }

    /// <summary>Cold full generation over a 10-file project.</summary>
    [Benchmark(Baseline = true, Description = "Generator cold: 10 files")]
    public GeneratorDriver Cold_10Files() => CSharpGeneratorDriver
        .Create(new TrulicGenerator().AsSourceGenerator())
        .AddAdditionalTexts([.. _texts10])
        .RunGenerators(_compilation);

    /// <summary>Cold full generation over a 50-file project.</summary>
    [Benchmark(Description = "Generator cold: 50 files")]
    public GeneratorDriver Cold_50Files() => CSharpGeneratorDriver
        .Create(new TrulicGenerator().AsSourceGenerator())
        .AddAdditionalTexts([.. _texts50])
        .RunGenerators(_compilation);

    /// <summary>
    /// The per-keystroke cost: one file edited against a warm 50-file driver.
    /// </summary>
    [Benchmark(Description = "Generator incremental: edit 1 of 50 files")]
    public GeneratorDriver IncrementalEdit_50Files() => _warmDriver50
        .ReplaceAdditionalText(_editTarget, _editedText)
        .RunGenerators(_compilation);

    // ----- Helpers

    private static AdditionalText[] BuildCorpus(int count)
    {
        var texts = new AdditionalText[count];
        for (var i = 0; i < count; i++)
            texts[i] = new InMemoryAdditionalText($"Gen{i}.trulic", ModuleSource(i, edited: false));
        return texts;
    }

    private static string ModuleSource(int index, bool edited) =>
        BenchmarkHelpers.GenerateModule($"Bench.Gen{index}",
            types: 2, shapes: 3, unions: 1, functions: edited ? 4 : 3,
            traits: 1, withVerify: true);

    private static void AssertGenerated(GeneratorDriver driver)
    {
        var result = driver.GetRunResult();
        var errors = result.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException(
                $"Generator corpus produced {errors.Count} error diagnostic(s); first: {errors[0].Id} {errors[0].GetMessage()}");
        if (result.GeneratedTrees.Length == 0)
            throw new InvalidOperationException("Generator corpus produced no generated source; benchmark would measure the diagnostic early-out.");
    }

    private sealed class InMemoryAdditionalText(string path, string content) : AdditionalText
    {
        private readonly SourceText _text = SourceText.From(content, Encoding.UTF8);
        public override string Path { get; } = path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }
}
