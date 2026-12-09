using System.Reflection;
using System.Runtime.Loader;
using BenchmarkDotNet.Attributes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification;
using Diagnostic = Trulic.Compiler.Diagnostics.Diagnostic;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Benchmarks;

/// <summary>
/// Semantic analysis of independent modules with no imports: two Integer functions and four verify rows per module.
/// Parsing, population checks, generated C# compilation, and row execution run only in setup.
/// </summary>
[MemoryDiagnoser]
[ShortRunJob]
public class SemanticScalingBenchmarks
{
    private const string SourcePopulationFailure = "Semantic scaling source population changed.";
    private const string AstPopulationFailure = "Semantic scaling AST population changed.";
    private const string ParseFailure = "Semantic scaling parse diagnostics are not empty.";
    private const string TailFailure = "Semantic scaling invalid-tail diagnostic ledger changed.";
    private ModuleDecl[] _one = null!;
    private ModuleDecl[] _ten = null!;
    private ModuleDecl[] _fifty = null!;
    private ModuleDecl[] _twoHundred = null!;

    [GlobalSetup]
    public void Setup()
    {
        var platform = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
            ?? throw new InvalidOperationException("Runtime metadata references are unavailable."))
            .Split(Path.PathSeparator);
        var references = platform.Append(typeof(VerifyEntry).Assembly.Location)
            .Distinct(StringComparer.Ordinal).Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        _one = Prepare(1, references);
        _ten = Prepare(10, references);
        _fifty = Prepare(50, references);
        _twoHundred = Prepare(200, references);
        AssertAnalysisPopulation(Analyze_1Module(), 1);
        AssertAnalysisPopulation(Analyze_10Modules(), 10);
        AssertAnalysisPopulation(Analyze_50Modules(), 50);
        AssertAnalysisPopulation(Analyze_200Modules(), 200);
    }

    [Benchmark(Baseline = true, Description = "Semantic analysis: 1 independent module")]
    public AnalysisResult Analyze_1Module() => SemanticAnalyzer.Analyze(_one);

    [Benchmark(Description = "Semantic analysis: 10 independent modules")]
    public AnalysisResult Analyze_10Modules() => SemanticAnalyzer.Analyze(_ten);

    [Benchmark(Description = "Semantic analysis: 50 independent modules")]
    public AnalysisResult Analyze_50Modules() => SemanticAnalyzer.Analyze(_fifty);

    [Benchmark(Description = "Semantic analysis: 200 independent modules")]
    public AnalysisResult Analyze_200Modules() => SemanticAnalyzer.Analyze(_twoHundred);

    private static ModuleDecl[] Prepare(int count, MetadataReference[] references)
    {
        var sources = Enumerable.Range(0, count).Select(SourceOf).ToArray();
        AssertSourcePopulation(sources, count);
        var modules = sources.Select(ParseStrict).ToArray();
        AssertAstPopulation(modules, count);
        var analyzed = SemanticAnalyzer.Analyze(modules);
        AssertAnalysisPopulation(analyzed, count);
        ValidateExecution(analyzed.Modules, count, references);

        RequireRejection(() => AssertSourcePopulation(sources[..^1], count), SourcePopulationFailure);
        RequireRejection(() => AssertAstPopulation(modules[..^1], count), AstPopulationFailure);
        var missingDeclaration = modules.ToArray();
        missingDeclaration[^1] = modules[^1] with { Declarations = modules[^1].Declarations.Take(1).ToArray() };
        RequireRejection(() => AssertAstPopulation(missingDeclaration, count), AstPopulationFailure);
        var missingRow = modules.ToArray();
        var function = (FunctionDecl)modules[^1].Declarations[0];
        missingRow[^1] = modules[^1] with
        {
            Declarations = [function with
            {
                VerifyBlocks = [function.VerifyBlocks[0] with { Assertions = function.VerifyBlocks[0].Assertions.Take(1).ToArray() }]
            }, modules[^1].Declarations[1]]
        };
        RequireRejection(() => AssertAstPopulation(missingRow, count), AstPopulationFailure);
        RequireRejection(() => ParseStrict(sources[^1] + "\npure MalformedTail("), ParseFailure);
        AssertInvalidSemanticTail(modules, sources[^1]);
        return modules;
    }

    private static void AssertAnalysisPopulation(AnalysisResult result, int count)
    {
        if (result.Diagnostics.Count != 0 || result.ModuleDiagnostics.Count != 0)
            throw new InvalidOperationException("Semantic scaling corpus must have no diagnostics: "
                + string.Join("\n", result.Diagnostics));
        AssertAstPopulation(result.Modules, count);
    }

    private static ModuleDecl ParseStrict(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        if (module is null || diagnostics.Count != 0)
            throw new InvalidOperationException(ParseFailure);
        return module;
    }

    private static void AssertSourcePopulation(IReadOnlyList<string> sources, int count)
    {
        if (sources.Count != count) throw new InvalidOperationException(SourcePopulationFailure);
        for (var index = 0; index < count; index++)
        {
            var rawLines = sources[index].Split('\n').Select(line => line.TrimEnd()).ToArray();
            var lines = rawLines.Select(line => line.Trim()).ToArray();
            var declarations = new[] { "module " + ModuleOf(index),
                $"pure Add{index}(amount: Integer): Integer", $"pure Compute{index}(a: Integer, b: Integer): Integer" };
            if (!lines.Where(line => line.StartsWith("module ", StringComparison.Ordinal))
                    .SequenceEqual(["module " + ModuleOf(index)], StringComparer.Ordinal)
                || !rawLines.Where(line => line.Length > 0 && !char.IsWhiteSpace(line[0]) && line is not "{" and not "}")
                    .SequenceEqual(declarations, StringComparer.Ordinal)
                || lines.Any(line => line.StartsWith("import ", StringComparison.Ordinal))
                || !lines.Where(line => line.StartsWith("pure ", StringComparison.Ordinal)).SequenceEqual(
                    [$"pure Add{index}(amount: Integer): Integer", $"pure Compute{index}(a: Integer, b: Integer): Integer"],
                    StringComparer.Ordinal)
                || !lines.Where(line => line.StartsWith("verify ", StringComparison.Ordinal))
                    .SequenceEqual(["verify \"add\" {", "verify \"both branches\" {"], StringComparer.Ordinal)
                || !lines.Where(line => line.StartsWith('('))
                    .SequenceEqual(["(0) == 1", "(5) == 6", "(a: 3, b: 1) == 4", "(a: 1, b: 2) == 2"], StringComparer.Ordinal))
                throw new InvalidOperationException(SourcePopulationFailure);
        }
    }

    private static void AssertAstPopulation(IReadOnlyList<ModuleDecl> modules, int count)
    {
        if (modules.Count != count) throw new InvalidOperationException(AstPopulationFailure);
        for (var index = 0; index < count; index++)
        {
            var module = modules[index];
            if (module.Name != ModuleOf(index) || module.IsExtern || module.Imports.Count != 0
                || module.Declarations.Count != 2 || module.Declarations.Any(declaration => declaration is not FunctionDecl))
                throw new InvalidOperationException(AstPopulationFailure);
            for (var ordinal = 0; ordinal < 2; ordinal++)
            {
                var function = (FunctionDecl)module.Declarations[ordinal];
                string[] names = ordinal == 0 ? ["amount"] : ["a", "b"];
                if (function.Name != (ordinal == 0 ? $"Add{index}" : $"Compute{index}")
                    || function.Kind != FunctionKind.Pure || function.ReturnType.Name != "Integer"
                    || function.ReturnType.TypeArgs.Count != 0 || function.Body is null
                    || !function.Params.Select(parameter => parameter.Name).SequenceEqual(names, StringComparer.Ordinal)
                    || function.Params.Any(parameter => parameter.Type.Name != "Integer" || parameter.Type.TypeArgs.Count != 0)
                    || function.VerifyBlocks.Count != 1 || function.VerifyBlocks[0].Assertions.Count != 2
                    || function.VerifyBlocks[0].Name != (ordinal == 0 ? "add" : "both branches"))
                    throw new InvalidOperationException(AstPopulationFailure);
            }
        }
    }

    private static void AssertInvalidSemanticTail(ModuleDecl[] modules, string source)
    {
        var invalid = modules.ToArray();
        invalid[^1] = ParseStrict(source + "\ntype InvalidTail: Zzzzqqqq");
        var result = SemanticAnalyzer.Analyze(invalid);
        var expected = new Diagnostic("TRULIC2001", "Type 'Zzzzqqqq' is not defined", DiagnosticSeverity.Error,
            new SourceLocation(source.Count(character => character == '\n') + 2, 19));
        void AssertLedger(AnalysisResult actual)
        {
            if (!actual.Diagnostics.SequenceEqual([expected])
                || !actual.ModuleDiagnostics.SequenceEqual([new ModuleDiagnostic(modules[^1].Name, expected)]))
                throw new InvalidOperationException(TailFailure);
        }
        AssertLedger(result);
        RequireRejection(() => AssertLedger(result with { Diagnostics = [], ModuleDiagnostics = [] }), TailFailure);
        RequireRejection(() => AssertLedger(result with { Diagnostics = [expected, expected] }), TailFailure);
        RequireRejection(() => AssertLedger(result with
        {
            Diagnostics = [expected with { Location = new SourceLocation(1, 1) }]
        }), TailFailure);
    }

    private static void ValidateExecution(IReadOnlyList<ModuleDecl> modules, int count, MetadataReference[] references)
    {
        var paths = Enumerable.Range(0, count).Select(PathOf).ToArray();
        var sources = CodeGenPipeline.EmitProject(modules, paths);
        var expectedHints = Enumerable.Range(0, count).SelectMany(index => new[]
            { $"Rule{index}Functions.g.cs", $"{ModuleOf(index)}.__TrulicVerificationManifest.g.cs" }).Order(StringComparer.Ordinal);
        if (!sources.Select(source => source.HintName).Order(StringComparer.Ordinal).SequenceEqual(expectedHints, StringComparer.Ordinal))
            throw new InvalidOperationException("Semantic scaling generated-file population changed.");
        var compilation = CSharpCompilation.Create("SemanticScaling_" + Guid.NewGuid().ToString("N"),
            sources.Select(source => CSharpSyntaxTree.ParseText(source.SourceText, path: source.HintName)), references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        if (!emitted.Success)
            throw new InvalidOperationException("Semantic scaling corpus emits invalid C#: " + string.Join("\n", emitted.Diagnostics));
        var context = new AssemblyLoadContext(compilation.AssemblyName!, isCollectible: true);
        try
        {
            stream.Position = 0;
            var assembly = context.LoadFromStream(stream);
            var entries = new List<VerifyEntry>();
            for (var index = 0; index < count; index++)
            {
                var functions = assembly.GetType($"{ModuleOf(index)}.Rule{index}Functions", throwOnError: true)!
                    .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
                if (!functions.Select(method => method.Name).Order(StringComparer.Ordinal)
                        .SequenceEqual(new[] { $"Add{index}", $"Compute{index}" }.Order(StringComparer.Ordinal), StringComparer.Ordinal))
                    throw new InvalidOperationException("Semantic scaling runtime function population changed.");
                var add = functions.Single(method => method.Name == $"Add{index}");
                var compute = functions.Single(method => method.Name == $"Compute{index}");
                foreach (var amount in new long[] { -2, 0, 5 })
                    if (add.Invoke(null, [amount]) is not long actual || actual != amount + 1)
                        throw new InvalidOperationException("Semantic scaling add disagrees with its arithmetic oracle.");
                foreach (var (a, b, expected) in new (long, long, long)[] { (3, 1, 4), (1, 2, 2), (2, 2, 4) })
                    if (compute.Invoke(null, [a, b]) is not long actual || actual != expected)
                        throw new InvalidOperationException("Semantic scaling compute disagrees with its arithmetic oracle.");
                var manifest = assembly.GetType($"{ModuleOf(index)}.Verification.__TrulicVerificationManifest", throwOnError: true)!;
                entries.AddRange((IReadOnlyList<VerifyEntry>)manifest.GetField("VerifyEntries")!.GetValue(null)!);
            }
            var expectedRows = Enumerable.Range(0, count).SelectMany(index => new[]
            {
                ($"Add{index}_add_Case1", $"{ModuleOf(index)}.Add{index}", PathOf(index), "add"),
                ($"Add{index}_add_Case2", $"{ModuleOf(index)}.Add{index}", PathOf(index), "add"),
                ($"Compute{index}_both_branches_Case1", $"{ModuleOf(index)}.Compute{index}", PathOf(index), "both branches"),
                ($"Compute{index}_both_branches_Case2", $"{ModuleOf(index)}.Compute{index}", PathOf(index), "both branches")
            }).OrderBy(row => row.Item1, StringComparer.Ordinal).ToArray();
            if (!entries.Select(entry => (entry.Name, entry.TargetFunction, entry.SourceFile, entry.Block))
                    .OrderBy(row => row.Name, StringComparer.Ordinal).SequenceEqual(expectedRows))
                throw new InvalidOperationException("Semantic scaling verify-entry population changed.");
            var results = VerificationExecutor.Run(entries);
            var expectedResults = expectedRows.Select(row => (row.Item1, row.Item2, row.Item3, VerificationState.Verified));
            if (!results.Select(result => (result.EntryName, result.TargetFunction, result.SourceFile, result.State))
                    .OrderBy(row => row.EntryName, StringComparer.Ordinal).SequenceEqual(expectedResults))
                throw new InvalidOperationException("Semantic scaling executed-row population changed.");
            foreach (var state in Enum.GetValues<VerificationState>())
                if (results.Count(result => result.State == state) != (state == VerificationState.Verified ? 4 * count : 0))
                    throw new InvalidOperationException($"Semantic scaling verify-state count changed for {state}.");
        }
        finally
        {
            context.Unload();
        }
    }

    private static void RequireRejection(Action assertion, string expectedMessage)
    {
        try { assertion(); }
        catch (InvalidOperationException exception) when (exception.Message == expectedMessage) { return; }
        throw new InvalidOperationException("Semantic scaling guard accepted its negative control: " + expectedMessage);
    }

    private static string ModuleOf(int index) => $"Bench.SemanticScaling.Rule{index}";
    private static string PathOf(int index) => $"Rule{index}.trulic";
    private static string SourceOf(int index) => $$"""
        module {{ModuleOf(index)}}

        pure Add{{index}}(amount: Integer): Integer
          verify "add" {
            (0) == 1
            (5) == 6
          }
        {
          return amount + 1;
        }

        pure Compute{{index}}(a: Integer, b: Integer): Integer
          verify "both branches" {
            (a: 3, b: 1) == 4
            (a: 1, b: 2) == 2
          }
        {
          if (a > b) {
            return a + b;
          } else {
            return a * b;
          }
        }
        """;
}
