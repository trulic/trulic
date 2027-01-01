using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using BenchmarkDotNet.Attributes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Trulic.Compiler.Analysis;
using Trulic.Runtime.Internal.Verification;
using Trulic.SourceGenerator;

namespace Trulic.Benchmarks;

/// <summary>
/// Cold generation, warm unchanged runs, and replacements against the same 50-file driver.
/// Setup compiles every generated file and checks the function and verify-row populations.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class SourceGeneratorBenchmarks
{
    private CSharpCompilation _compilation = null!;
    private CSharpCompilation _validationCompilation = null!;
    private AdditionalText[] _texts10 = null!;
    private AdditionalText[] _texts50 = null!;
    private GeneratorDriver _warmDriver50 = null!;
    private AdditionalText _editTarget = null!;
    private AdditionalText _identicalText = null!;
    private AdditionalText _addedFunctionText = null!;
    private AdditionalText _bodyEditedText = null!;

    [GlobalSetup]
    public void Setup()
    {
        // Generation reads only AdditionalTexts; compilation of its output stays outside measurement.
        _compilation = CSharpCompilation.Create(
            "Trulic.Bench.Generated",
            references: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var platformAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
            ?? throw new InvalidOperationException("Runtime reference assemblies are unavailable."))
            .Split(Path.PathSeparator);
        _validationCompilation = _compilation.WithReferences(platformAssemblies
            .Append(typeof(VerifyEntry).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(path => MetadataReference.CreateFromFile(path)));

        _texts10 = BuildCorpus(10);
        _texts50 = BuildCorpus(50);
        _warmDriver50 = RunCold(_texts50);

        var editIndex = _texts50.Length / 2;
        _editTarget = _texts50[editIndex];
        var originalText = _editTarget.GetText()
            ?? throw new InvalidOperationException("The replacement fixture has no source text.");
        _identicalText = new InMemoryAdditionalText(_editTarget.Path, originalText.ToString());
        if (ReferenceEquals(_editTarget, _identicalText) ||
            !string.Equals(_editTarget.Path, _identicalText.Path, StringComparison.Ordinal) ||
            !originalText.ContentEquals(_identicalText.GetText()!))
            throw new InvalidOperationException("The replacement must have a distinct identity and identical path and content.");
        _addedFunctionText = new InMemoryAdditionalText(_editTarget.Path,
            ModuleSource(editIndex, functions: 4));
        var bodySource = ModuleSource(editIndex);
        var comparison = bodySource.IndexOf("if (a > b)", StringComparison.Ordinal);
        if (comparison < 0)
            throw new InvalidOperationException("The body-edit fixture has no comparison to edit.");
        _bodyEditedText = new InMemoryAdditionalText(_editTarget.Path,
            bodySource.Insert(comparison + "if (a >".Length, "="));

        AssertGenerated(RunCold(_texts10), 10);
        var baseline = AssertGenerated(_warmDriver50, 50);
        AssertUnchanged(WarmUnchanged_50Files(), baseline, "unchanged inputs");
        AssertUnchanged(IdenticalContentReplacement_50Files(), baseline, "identical-content replacement");
        AssertEdited(IncrementalEdit_50Files(), _addedFunctionText,
            EditKind.AddFunction, editIndex, baseline);
        AssertEdited(IncrementalBodyEdit_50Files(), _bodyEditedText,
            EditKind.Body, editIndex, baseline);
    }

    [Benchmark(Baseline = true, Description = "Generator cold: 10 files")]
    public GeneratorDriver Cold_10Files() => RunCold(_texts10);

    [Benchmark(Description = "Generator cold: 50 files")]
    public GeneratorDriver Cold_50Files() => RunCold(_texts50);

    [Benchmark(Description = "Generator warm: unchanged 50 files")]
    public GeneratorDriver WarmUnchanged_50Files() => _warmDriver50.RunGenerators(_compilation);

    [Benchmark(Description = "Generator incremental: identical-content replacement in 1 of 50 files")]
    public GeneratorDriver IdenticalContentReplacement_50Files() => _warmDriver50
        .ReplaceAdditionalText(_editTarget, _identicalText)
        .RunGenerators(_compilation);

    [Benchmark(Description = "Generator incremental: add function in 1 of 50 files")]
    public GeneratorDriver IncrementalEdit_50Files() => _warmDriver50
        .ReplaceAdditionalText(_editTarget, _addedFunctionText)
        .RunGenerators(_compilation);

    [Benchmark(Description = "Generator incremental: body edit in 1 of 50 files")]
    public GeneratorDriver IncrementalBodyEdit_50Files() => _warmDriver50
        .ReplaceAdditionalText(_editTarget, _bodyEditedText)
        .RunGenerators(_compilation);

    // A project's root trulic.json rides along as an AdditionalFile; without
    // one the generator warns TRULIC4011, which the corpus must not carry.
    private static readonly AdditionalText ProjectConfig = new InMemoryAdditionalText("trulic.json", "{}");

    private GeneratorDriver RunCold(AdditionalText[] texts) => CSharpGeneratorDriver
        .Create(new TrulicGenerator().AsSourceGenerator())
        .AddAdditionalTexts([.. texts, ProjectConfig])
        .RunGenerators(_compilation);

    private static AdditionalText[] BuildCorpus(int count) => Enumerable.Range(0, count)
        .Select(i => (AdditionalText)new InMemoryAdditionalText($"Gen{i}.trulic", ModuleSource(i)))
        .ToArray();

    private static string ModuleSource(int index, int functions = 3) =>
        BenchmarkHelpers.GenerateModule($"Bench.Gen{index}",
            types: 2, shapes: 3, unions: 1, functions: functions,
            traits: 1, withVerify: true);

    private static void AssertUnchanged(GeneratorDriver driver,
        IReadOnlyDictionary<string, string> baseline, string workload)
    {
        var actual = GeneratedSources(driver, 50);
        foreach (var (hint, source) in baseline)
            if (!string.Equals(source, actual[hint], StringComparison.Ordinal))
                throw new InvalidOperationException($"Generator {workload} changes output: {hint}.");
    }

    /// <summary>Checks output isolation from <see cref="LogicHasher.ComputeTargetHashes"/> across unimported modules.</summary>
    private void AssertEdited(GeneratorDriver driver, AdditionalText editedText,
        EditKind edit, int editIndex, IReadOnlyDictionary<string, string> baseline)
    {
        var actual = AssertGenerated(driver, 50, edit, editIndex);
        var editedCorpus = _texts50.ToArray();
        editedCorpus[editIndex] = editedText;
        var cold = GeneratedSources(RunCold(editedCorpus), 50);
        foreach (var (hint, source) in cold)
            if (!string.Equals(source, actual[hint], StringComparison.Ordinal))
                throw new InvalidOperationException($"Incremental {edit} output differs from cold output: {hint}.");

        if (edit == EditKind.Body)
        {
            var changed = actual.Keys.Where(hint =>
                    !string.Equals(actual[hint], baseline[hint], StringComparison.Ordinal))
                .Order(StringComparer.Ordinal);
            var expected = new[]
            {
                $"Bench.Gen{editIndex}.__TrulicVerificationManifest.g.cs",
                $"Gen{editIndex}Functions.g.cs",
            }.Order(StringComparer.Ordinal);
            if (!changed.SequenceEqual(expected, StringComparer.Ordinal))
                throw new InvalidOperationException("The body edit must change exactly its functions file and its verification manifest.");
        }
    }

    private static Dictionary<string, string> GeneratedSources(GeneratorDriver driver, int moduleCount)
    {
        var result = driver.GetRunResult();
        if (result.Results.Length != 1 || result.Results[0].Exception is not null)
            throw new InvalidOperationException("The generator did not complete exactly one successful run.");
        if (result.Diagnostics.Length != 0)
            throw new InvalidOperationException(
                $"Generator corpus produced {result.Diagnostics.Length} diagnostic(s); first: {result.Diagnostics[0]}.");

        var sources = result.Results[0].GeneratedSources.ToDictionary(
            source => source.HintName, source => source.SourceText.ToString(), StringComparer.Ordinal);
        var expectedHints = Enumerable.Range(0, moduleCount).SelectMany(i => new[]
        {
            $"Bench.Gen{i}.Alias0.g.cs", $"Bench.Gen{i}.Alias1.g.cs",
            $"Bench.Gen{i}.ITrait0.g.cs", $"Bench.Gen{i}.Status0.g.cs",
            $"Bench.Gen{i}.Entity0.g.cs", $"Bench.Gen{i}.Entity1.g.cs", $"Bench.Gen{i}.Entity2.g.cs",
            $"Gen{i}Functions.g.cs",
            $"Bench.Gen{i}.__TrulicVerificationManifest.g.cs"
        }).Append("__TrulicParseSupport.g.cs").Order(StringComparer.Ordinal);
        if (result.GeneratedTrees.Length != moduleCount * 9 + 1 ||
            !sources.Keys.Order(StringComparer.Ordinal).SequenceEqual(expectedHints, StringComparer.Ordinal))
            throw new InvalidOperationException($"Generator corpus must produce 9 files per module and one shared parser helper ({moduleCount} modules).");
        return sources;
    }

    private Dictionary<string, string> AssertGenerated(GeneratorDriver driver, int moduleCount,
        EditKind edit = EditKind.None, int editIndex = -1)
    {
        var sources = GeneratedSources(driver, moduleCount);
        var compilation = _validationCompilation
            .WithAssemblyName($"Trulic.Bench.Validation.{Guid.NewGuid():N}")
            .AddSyntaxTrees(driver.GetRunResult().GeneratedTrees);
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        if (!emitted.Success)
            throw new InvalidOperationException("Generator corpus produced invalid C#: " +
                string.Join(Environment.NewLine, emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));

        var loadContext = new AssemblyLoadContext(compilation.AssemblyName!, isCollectible: true);
        try
        {
            stream.Position = 0;
            var assembly = loadContext.LoadFromStream(stream);
            for (var i = 0; i < moduleCount; i++)
            {
                var functionCount = edit == EditKind.AddFunction && i == editIndex ? 4 : 3;
                var functions = assembly.GetType($"Bench.Gen{i}.Gen{i}Functions", throwOnError: true)!
                    .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
                var expectedNames = Enumerable.Range(0, functionCount).Select(f => $"Compute{f}")
                    .Order(StringComparer.Ordinal);
                if (!functions.Select(f => f.Name).Order(StringComparer.Ordinal)
                    .SequenceEqual(expectedNames, StringComparer.Ordinal))
                    throw new InvalidOperationException($"Module Gen{i} has the wrong function population.");
                foreach (var function in functions)
                {
                    AssertValue(function, 3, 1, 4);
                    AssertValue(function, 1, 2, 2);
                    var equalResult = edit == EditKind.Body && i == editIndex && function.Name == "Compute0" ? 6 : 9;
                    AssertValue(function, 3, 3, equalResult);
                }

                var manifest = assembly.GetType($"Bench.Gen{i}.Verification.__TrulicVerificationManifest", throwOnError: true)!;
                var entries = (IReadOnlyList<VerifyEntry>)manifest.GetField("VerifyEntries")!.GetValue(null)!;
                var targets = Enumerable.Range(0, functionCount)
                    .SelectMany(f => Enumerable.Repeat($"Bench.Gen{i}.Compute{f}", 2)).Order(StringComparer.Ordinal);
                if (entries.Count != functionCount * 2 ||
                    !entries.Select(e => e.TargetFunction).Order(StringComparer.Ordinal)
                        .SequenceEqual(targets, StringComparer.Ordinal) ||
                    entries.Any(e => !string.Equals(e.SourceFile, $"Gen{i}.trulic", StringComparison.Ordinal)))
                    throw new InvalidOperationException($"Module Gen{i} has the wrong verification-row population or source paths.");
            }
        }
        finally
        {
            loadContext.Unload();
        }
        return sources;
    }

    private static void AssertValue(MethodInfo function, long a, long b, long expected)
    {
        var actual = function.Invoke(null, [a, b]);
        if (actual is not long value || value != expected)
            throw new InvalidOperationException(
                $"{function.DeclaringType!.FullName}.{function.Name}({a}, {b}) returned {actual}; expected {expected}.");
    }

    private enum EditKind { None, AddFunction, Body }

    private sealed class InMemoryAdditionalText(string path, string content) : AdditionalText
    {
        private readonly SourceText _text = SourceText.From(content, Encoding.UTF8);
        public override string Path { get; } = path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }
}
