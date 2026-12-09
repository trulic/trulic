using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using BenchmarkDotNet.Attributes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Trulic.Runtime.Internal.Verification;
using Trulic.SourceGenerator;
using Trulic.Verification;

namespace Trulic.Benchmarks;

/// <summary>
/// Generation over 50 fee-rule modules: one shared policy, 12 importers, 35 downstream rules, and two independent rules.
/// Setup compiles generated output, probes functions, and executes every verify row outside measurement.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class SourceGeneratorDependencyBenchmarks
{
    private const int ModuleCount = 50;
    private const int ProductCount = 12;
    private const int DependentCount = 48;
    private const int LeafIndex = 49;
    private static readonly long[] ExpectedBaseFees =
    [
        1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13,
        15, 17, 19, 21, 23, 25, 27, 29, 31, 33, 35, 37,
        27, 29, 31, 33, 35, 37, 39, 41, 43, 45, 47, 49,
        39, 41, 43, 45, 47, 49, 51, 53, 55, 57, 59, 48, 49,
    ];
    private AdditionalText[] _inputs = null!;
    private AdditionalText _upstreamEdit = null!;
    private AdditionalText _leafEdit = null!;
    private GeneratorDriver _warmDriver = null!;
    private CSharpCompilation _host = null!;
    private CSharpCompilation _validationHost = null!;

    [GlobalSetup]
    public void Setup()
    {
        if (ExpectedBaseFees.Length != ModuleCount)
            throw new InvalidOperationException("The independent fee oracle must name all 50 modules.");
        _host = CSharpCompilation.Create("Trulic.DependencyBench.Host",
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var platform = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
            ?? throw new InvalidOperationException("Runtime metadata references are unavailable."))
            .Split(Path.PathSeparator);
        _validationHost = _host.WithReferences(platform.Append(typeof(VerifyEntry).Assembly.Location)
            .Distinct(StringComparer.Ordinal).Select(path => MetadataReference.CreateFromFile(path)));
        _inputs = Enumerable.Range(0, ModuleCount)
            .Select(index => (AdditionalText)new MemoryText(PathOf(index), SourceOf(index, edited: false))).ToArray();
        _upstreamEdit = new MemoryText(PathOf(0), SourceOf(0, edited: true));
        _leafEdit = new MemoryText(PathOf(LeafIndex), SourceOf(LeafIndex, edited: true));
        _warmDriver = Cold_50DependencyModules();
        var baseline = SourcesOf(_warmDriver);
        ValidateExecution(_warmDriver, editedIndex: -1);
        ValidateEdit(UpstreamBodyEdit_50DependencyModules(), _upstreamEdit, 0, baseline);
        ValidateEdit(UnrelatedLeafBodyEdit_50DependencyModules(), _leafEdit, LeafIndex, baseline);
        var missing = new Dictionary<string, string>(baseline, StringComparer.Ordinal);
        missing.Remove(FunctionHint(0));
        RequireRejection(() => AssertSourcePopulation(missing), "a missing generated file");
        RequireRejection(() => AssertChanges(baseline, baseline, 0), "an unchanged upstream edit");
        RequireRejection(() => AssertChanges(baseline, baseline, LeafIndex), "an unchanged leaf edit");
    }

    [Benchmark(Baseline = true, Description = "Generator cold: 50 dependent fee-rule modules")]
    public GeneratorDriver Cold_50DependencyModules() => RunCold(_inputs);

    [Benchmark(Description = "Generator edit: shared policy used by 47 other modules")]
    public GeneratorDriver UpstreamBodyEdit_50DependencyModules() => _warmDriver
        .ReplaceAdditionalText(_inputs[0], _upstreamEdit).RunGenerators(_host);

    [Benchmark(Description = "Generator edit: one independent fee-rule module")]
    public GeneratorDriver UnrelatedLeafBodyEdit_50DependencyModules() => _warmDriver
        .ReplaceAdditionalText(_inputs[LeafIndex], _leafEdit).RunGenerators(_host);

    // Without the project's trulic.json the generator warns TRULIC4011.
    private static readonly AdditionalText ProjectConfig = new MemoryText("trulic.json", "{}");

    private GeneratorDriver RunCold(AdditionalText[] inputs) => CSharpGeneratorDriver
        .Create(new TrulicGenerator().AsSourceGenerator()).AddAdditionalTexts([.. inputs, ProjectConfig]).RunGenerators(_host);

    private void ValidateEdit(GeneratorDriver driver, AdditionalText replacement, int editedIndex,
        IReadOnlyDictionary<string, string> baseline)
    {
        var actual = SourcesOf(driver);
        var freshInputs = _inputs.ToArray();
        freshInputs[editedIndex] = replacement;
        var expected = SourcesOf(RunCold(freshInputs));
        if (!expected.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .SequenceEqual(actual.OrderBy(pair => pair.Key, StringComparer.Ordinal)))
            throw new InvalidOperationException("Incremental output differs from fresh generation.");
        AssertChanges(baseline, actual, editedIndex);
        ValidateExecution(driver, editedIndex);
    }

    private static Dictionary<string, string> SourcesOf(GeneratorDriver driver)
    {
        var run = driver.GetRunResult();
        if (run.Results.Length != 1 || run.Results[0].Exception is not null || run.Diagnostics.Length != 0)
            throw new InvalidOperationException("Dependency corpus must complete without generator diagnostics.");
        var sources = run.Results[0].GeneratedSources.ToDictionary(
            source => source.HintName, source => source.SourceText.ToString(), StringComparer.Ordinal);
        AssertSourcePopulation(sources);
        return sources;
    }

    private static void AssertSourcePopulation(IReadOnlyDictionary<string, string> sources)
    {
        var expected = Enumerable.Range(0, ModuleCount)
            .SelectMany(index => new[] { FunctionHint(index), ManifestHint(index) }).Order(StringComparer.Ordinal);
        if (sources.Count != ModuleCount * 2 || !sources.Keys.Order(StringComparer.Ordinal)
            .SequenceEqual(expected, StringComparer.Ordinal))
            throw new InvalidOperationException("Dependency corpus must emit exactly 100 named files.");
    }

    private static void AssertChanges(IReadOnlyDictionary<string, string> baseline,
        IReadOnlyDictionary<string, string> actual, int editedIndex)
    {
        AssertSourcePopulation(actual);
        var changed = actual.Keys.Where(hint => !string.Equals(actual[hint], baseline[hint], StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        IEnumerable<int> manifests = editedIndex == 0 ? Enumerable.Range(0, DependentCount) : [LeafIndex];
        var expected = manifests.Select(ManifestHint).Append(FunctionHint(editedIndex)).Order(StringComparer.Ordinal);
        if (!changed.SequenceEqual(expected, StringComparer.Ordinal))
            throw new InvalidOperationException("The edit changes an unexpected generated-file population.");
    }

    private void ValidateExecution(GeneratorDriver driver, int editedIndex)
    {
        var compilation = _validationHost.WithAssemblyName("DependencyValidation_" + Guid.NewGuid().ToString("N"))
            .AddSyntaxTrees(driver.GetRunResult().GeneratedTrees);
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        if (!emitted.Success)
            throw new InvalidOperationException("Dependency corpus produces invalid C#: " + string.Join("\n",
                emitted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)));
        var context = new AssemblyLoadContext(compilation.AssemblyName!, isCollectible: true);
        try
        {
            stream.Position = 0;
            var assembly = context.LoadFromStream(stream);
            var entries = new List<VerifyEntry>();
            for (var index = 0; index < ModuleCount; index++)
            {
                var functions = assembly.GetType($"{ModuleOf(index)}.Rule{index}Functions", throwOnError: true)!
                    .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
                if (functions.Length != 1 || functions[0].Name != FunctionOf(index))
                    throw new InvalidOperationException($"Module {index} has the wrong function population.");
                foreach (var input in new long[] { -2, 0, 5 })
                {
                    var expected = input + ExpectedBaseFees[index] + (Affected(index, editedIndex) ? 1 : 0);
                    if (functions[0].Invoke(null, [input]) is not long actual || actual != expected)
                        throw new InvalidOperationException($"Function {index} disagrees with the fee-rule fixture.");
                }
                var manifest = assembly.GetType($"{ModuleOf(index)}.Verification.__TrulicVerificationManifest", throwOnError: true)!;
                var rows = (IReadOnlyList<VerifyEntry>)manifest.GetField("VerifyEntries")!.GetValue(null)!;
                if (rows.Count != 1 || rows[0].Name != $"{FunctionOf(index)}_fee" ||
                    rows[0].TargetFunction != TargetOf(index) || rows[0].SourceFile != PathOf(index) || rows[0].Block != "fee")
                    throw new InvalidOperationException($"Module {index} has the wrong verify-row population.");
                entries.Add(rows[0]);
            }
            var results = VerificationExecutor.Run(entries);
            var expectedRows = Enumerable.Range(0, ModuleCount).Select(index =>
                (Entry: $"{FunctionOf(index)}_fee", Target: TargetOf(index), File: PathOf(index),
                    State: Affected(index, editedIndex) ? VerificationState.Failed : VerificationState.Verified))
                .OrderBy(row => row.Target, StringComparer.Ordinal).ToArray();
            var actualRows = results.Select(result =>
                (Entry: result.EntryName, Target: result.TargetFunction, File: result.SourceFile, State: result.State))
                .OrderBy(row => row.Target, StringComparer.Ordinal).ToArray();
            if (!actualRows.SequenceEqual(expectedRows))
                throw new InvalidOperationException("Executed verify rows disagree with the dependency graph.");
            foreach (var state in Enum.GetValues<VerificationState>())
                if (results.Count(result => result.State == state) != expectedRows.Count(row => row.State == state))
                    throw new InvalidOperationException($"Verify-state count changed for {state}.");
        }
        finally
        {
            context.Unload();
        }
    }

    private static bool Affected(int index, int editedIndex) =>
        editedIndex == 0 ? index < DependentCount : index == editedIndex;

    private static int ParentOf(int index) => index <= ProductCount ? 0 : 1 + (index - ProductCount - 1) % ProductCount;
    private static string ModuleOf(int index) => $"Bench.Dependency.Rule{index}";
    private static string FunctionOf(int index) => index == 0 ? "BaseFee" : $"Rule{index}Fee";
    private static string TargetOf(int index) => $"{ModuleOf(index)}.{FunctionOf(index)}";
    private static string PathOf(int index) => $"Rule{index}.trulic";
    private static string FunctionHint(int index) => $"Rule{index}Functions.g.cs";
    private static string ManifestHint(int index) => $"{ModuleOf(index)}.__TrulicVerificationManifest.g.cs";

    private static string SourceOf(int index, bool edited)
    {
        var dependent = index is > 0 and < DependentCount;
        var import = dependent ? $"import {ModuleOf(ParentOf(index))} {{ {FunctionOf(ParentOf(index))} }}" : "";
        var amount = index == 0 ? 1 : index;
        if (edited) amount++;
        var expression = dependent ? $"{FunctionOf(ParentOf(index))}(amount) + {amount}" : $"amount + {amount}";
        return $$"""
            module {{ModuleOf(index)}}
            {{import}}

            pure {{FunctionOf(index)}}(amount: Integer): Integer
              verify "fee" {
                (1) == {{1 + ExpectedBaseFees[index]}}
              }
            {
              return {{expression}};
            }
            """;
    }

    private static void RequireRejection(Action assertion, string defect)
    {
        try { assertion(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException($"Benchmark guard accepts {defect}.");
    }

    private sealed class MemoryText(string path, string content) : AdditionalText
    {
        private readonly SourceText _text = SourceText.From(content, Encoding.UTF8);
        public override string Path { get; } = path;
        public override SourceText GetText(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _text;
        }
    }
}
