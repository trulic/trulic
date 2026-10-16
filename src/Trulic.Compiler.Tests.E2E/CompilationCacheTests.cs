using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// <see cref="CompilationCache"/>: what its key reads, and what a hit returns.
/// </summary>
public sealed class CompilationCacheTests : IDisposable
{
    private const string Valid = "namespace Probe; public static class Answer { public static int Value => 42; }";

    private const string Broken =
        "namespace Probe; public static class Answer { public static int Value => missing; static void M() { int unused = 1; } }";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-cache-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static CSharpCompilation Build(
        string source = Valid,
        string path = "probe.cs",
        string assemblyName = "Probe",
        CSharpCompilationOptions? options = null,
        CSharpParseOptions? parse = null,
        IEnumerable<MetadataReference>? references = null) =>
        CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source, parse ?? CSharpParseOptions.Default, path)],
            references ?? RoslynReferences.Shared,
            options ?? RoslynReferences.NrtStrictOptions);

    [Theory]
    [InlineData("tree text")]
    [InlineData("tree path")]
    [InlineData("language version")]
    [InlineData("preprocessor symbol")]
    [InlineData("nullable context")]
    [InlineData("optimization level")]
    [InlineData("specific diagnostic option")]
    [InlineData("reference added")]
    [InlineData("reference removed")]
    [InlineData("stage")]
    public void TheKey_ChangesWithEachInput(string input)
    {
        var baseline = CompilationCache.Key(Build(), "emit");

        var changed = input switch
        {
            "tree text" => CompilationCache.Key(Build(source: Valid.Replace("42", "43", StringComparison.Ordinal)), "emit"),
            "tree path" => CompilationCache.Key(Build(path: "other.cs"), "emit"),
            "language version" => CompilationCache.Key(
                Build(parse: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp10)), "emit"),
            "preprocessor symbol" => CompilationCache.Key(
                Build(parse: CSharpParseOptions.Default.WithPreprocessorSymbols("PROBE")), "emit"),
            "nullable context" => CompilationCache.Key(
                Build(options: RoslynReferences.NrtStrictOptions.WithNullableContextOptions(NullableContextOptions.Disable)), "emit"),
            "optimization level" => CompilationCache.Key(
                Build(options: RoslynReferences.NrtStrictOptions.WithOptimizationLevel(OptimizationLevel.Release)), "emit"),
            "specific diagnostic option" => CompilationCache.Key(
                Build(options: RoslynReferences.NrtStrictOptions.WithSpecificDiagnosticOptions(
                    RoslynReferences.NrtStrictOptions.SpecificDiagnosticOptions.SetItem("CS0168", ReportDiagnostic.Error))), "emit"),
            "reference added" => CompilationCache.Key(
                Build(references: RoslynReferences.Shared.Append(
                    MetadataReference.CreateFromFile(typeof(CompilationCacheTests).Assembly.Location))), "emit"),
            "reference removed" => CompilationCache.Key(Build(references: RoslynReferences.Shared.Skip(1)), "emit"),
            "stage" => CompilationCache.Key(Build(), "diagnostics"),
            _ => throw new ArgumentOutOfRangeException(nameof(input), input, null),
        };

        Assert.NotEqual(baseline, changed);
    }

    /// <summary>
    /// Two compilations built apart from the same inputs share a key, whatever their assembly names.
    /// Without this, every assertion that a key changes would pass on a key that is never stable.
    /// </summary>
    [Fact]
    public void TheKey_IsStableAndIgnoresTheAssemblyName()
    {
        Assert.Equal(
            CompilationCache.Key(Build(assemblyName: "Probe" + Guid.NewGuid().ToString("N")), "emit"),
            CompilationCache.Key(Build(assemblyName: "Probe" + Guid.NewGuid().ToString("N")), "emit"));
    }

    [Theory]
    [InlineData(Valid, true)]
    [InlineData(Broken, false)]
    public void AHit_ReturnsWhatTheMissStored(string source, bool succeeds)
    {
        var miss = new CompilationCache(_root).EmitOrReuse(Build(source, assemblyName: "First"));

        Assert.Equal(succeeds, miss.Success);
        Assert.Equal(succeeds, miss.Image is not null);
        if (!succeeds)
        {
            Assert.Contains(miss.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Location.StartsWith("probe.cs(1,", StringComparison.Ordinal));
            Assert.Contains(miss.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning);
        }

        // A second instance reads only what the first left on disk.
        var cache = new CompilationCache(_root);
        var hit = cache.EmitOrReuse(Build(source, assemblyName: "Second"));

        Assert.Equal((1, 0), (cache.Hits, cache.Misses));
        Assert.Equal(miss.Success, hit.Success);
        Assert.Equal(miss.Diagnostics, hit.Diagnostics);
        Assert.Equal(miss.Image, hit.Image);
    }

    [Fact]
    public void ADiagnosticsHit_ReturnsWhatTheMissStored()
    {
        var miss = new CompilationCache(_root).DiagnoseOrReuse(Build(Broken));
        Assert.Contains(miss, d => d.Severity == DiagnosticSeverity.Error);

        var cache = new CompilationCache(_root);
        var hit = cache.DiagnoseOrReuse(Build(Broken));

        Assert.Equal((1, 0), (cache.Hits, cache.Misses));
        Assert.Equal(miss, hit);
    }

    /// <summary>CI deletes the files a run did not write or touch.</summary>
    [Fact]
    public void AHit_MarksItsEntryUsed()
    {
        new CompilationCache(_root).EmitOrReuse(Build());
        var key = CompilationCache.Key(Build(), "emit");
        string[] files = [Path.Combine(_root, key + ".json"), Path.Combine(_root, key + ".dll")];
        var old = DateTime.UtcNow.AddDays(-1);
        foreach (var file in files) File.SetLastWriteTimeUtc(file, old);

        var cache = new CompilationCache(_root);
        cache.EmitOrReuse(Build());

        Assert.Equal((1, 0), (cache.Hits, cache.Misses));
        Assert.All(files, file => Assert.True(File.GetLastWriteTimeUtc(file) > old.AddHours(23), file));
    }

    [Theory]
    [InlineData("metadata is not JSON")]
    [InlineData("metadata is empty")]
    [InlineData("metadata is null")]
    [InlineData("image is truncated")]
    [InlineData("image is missing")]
    public void ACorruptEntry_IsAMiss(string corruption)
    {
        var stored = new CompilationCache(_root).EmitOrReuse(Build());
        var key = CompilationCache.Key(Build(), "emit");
        var metadata = Path.Combine(_root, key + ".json");
        var image = Path.Combine(_root, key + ".dll");
        Assert.True(File.Exists(metadata) && File.Exists(image));

        switch (corruption)
        {
            case "metadata is not JSON": File.WriteAllText(metadata, "{\"Success\":tr"); break;
            case "metadata is empty": File.WriteAllBytes(metadata, []); break;
            case "metadata is null": File.WriteAllText(metadata, "null"); break;
            case "image is truncated": File.WriteAllBytes(image, File.ReadAllBytes(image)[..^1]); break;
            case "image is missing": File.Delete(image); break;
            default: throw new ArgumentOutOfRangeException(nameof(corruption), corruption, null);
        }

        var cache = new CompilationCache(_root);
        var recomputed = cache.EmitOrReuse(Build());

        Assert.Equal((0, 1), (cache.Hits, cache.Misses));
        Assert.True(stored.Success && recomputed.Success && recomputed.Image is not null);

        // The miss replaced the corrupt entry. Emit is not deterministic here, so equal images prove a read.
        var reread = cache.EmitOrReuse(Build());
        Assert.Equal((1, 1), (cache.Hits, cache.Misses));
        Assert.Equal(recomputed.Image, reread.Image);
    }

    [Theory]
    [InlineData("src/Trulic.Runtime/Option.cs")]
    [InlineData("src/Trulic.Runtime/Trulic.Runtime.csproj")]
    [InlineData("src/Trulic.Runtime/PublicAPI.Unshipped.txt")]
    [InlineData("src/Directory.Build.props")]
    [InlineData("src/Directory.Packages.props")]
    [InlineData("global.json")]
    public void TheRuntimeKey_ChangesWithEachBuildInput(string input)
    {
        var repo = FakeRepository();
        var before = CompilationCache.HashRuntimeInputs(repo);

        File.AppendAllText(Path.Combine(repo, input), "\n");

        Assert.NotEqual(before, CompilationCache.HashRuntimeInputs(repo));
    }

    [Theory]
    [InlineData("src/Trulic.Runtime/obj/Release/stamp.cs")]
    [InlineData("src/Trulic.Runtime/bin/Release/Trulic.Runtime.dll")]
    [InlineData("src/Trulic.Compiler/Unrelated.cs")]
    public void TheRuntimeKey_IgnoresBuildOutputAndOtherProjects(string input)
    {
        var repo = FakeRepository();
        var before = CompilationCache.HashRuntimeInputs(repo);

        File.AppendAllText(Path.Combine(repo, input), "\n");

        Assert.Equal(before, CompilationCache.HashRuntimeInputs(repo));
    }

    private string FakeRepository()
    {
        foreach (var file in new[]
                 {
                     "src/Trulic.Runtime/Option.cs", "src/Trulic.Runtime/Trulic.Runtime.csproj",
                     "src/Trulic.Runtime/PublicAPI.Unshipped.txt", "src/Trulic.Runtime/obj/Release/stamp.cs",
                     "src/Trulic.Runtime/bin/Release/Trulic.Runtime.dll", "src/Trulic.Compiler/Unrelated.cs",
                     "src/Directory.Build.props", "src/Directory.Packages.props", "global.json",
                 })
        {
            var path = Path.Combine(_root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file);
        }
        return _root;
    }
}
