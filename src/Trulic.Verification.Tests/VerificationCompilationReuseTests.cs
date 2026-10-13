using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Verification.Internal;
using Xunit;

namespace Trulic.Verification.Tests;

public sealed class VerificationCompilationReuseTests
{
    [Fact]
    public void Compilation_CustomReferences_DoNotInitializeDefaultMetadata()
    {
        var context = new AssemblyLoadContext(nameof(Compilation_CustomReferences_DoNotInitializeDefaultMetadata),
            isCollectible: true);
        try
        {
            var assembly = context.LoadFromAssemblyPath(typeof(VerificationPipeline).Assembly.Location);
            var pipeline = assembly.GetType(typeof(VerificationPipeline).FullName!)!;
            var cache = pipeline.GetField("CachedReferences", BindingFlags.NonPublic | BindingFlags.Static)!
                .GetValue(null)!;
            var isValueCreated = cache.GetType().GetProperty(nameof(Lazy<object>.IsValueCreated))!;
            Assert.Equal(false, isValueCreated.GetValue(cache));
            var factory = pipeline.GetMethod("CreateCompilation", BindingFlags.NonPublic | BindingFlags.Static)!;
            MetadataReference[] references = [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)];

            var compilation = (CSharpCompilation)factory.Invoke(null, [Array.Empty<SyntaxTree>(), references])!;

            Assert.Equal(references, compilation.ExternalReferences);
            Assert.Equal(false, isValueCreated.GetValue(cache));
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public void Compilation_EmptySourcesReuseTemplate_AcrossCallerArrays()
    {
        var firstReferences = VerificationPipeline.BuildReferences();
        var secondReferences = VerificationPipeline.BuildReferences();
        var first = VerificationPipeline.CreateCompilation([], firstReferences);
        var second = VerificationPipeline.CreateCompilation([], secondReferences);

        Assert.Equal(firstReferences, second.ExternalReferences);
        Assert.Same(first, second);
    }

    [Fact]
    public void Compilation_CustomReferences_PreserveOrderDuplicatesAndDiagnostics()
    {
        var references = VerificationPipeline.BuildReferences();
        var custom = references.Where(reference =>
            !reference.Display!.EndsWith("System.Console.dll", StringComparison.OrdinalIgnoreCase))
            .Reverse().Append(references[0]).ToArray();
        var tree = CSharpSyntaxTree.ParseText(
            "public static class Sample { public static void Run() => System.Console.WriteLine(1); }",
            path: "custom.cs");
        var actual = VerificationPipeline.CreateCompilation([tree], custom);
        var expected = CSharpCompilation.Create(actual.AssemblyName, [tree], custom,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        Assert.Equal(custom, actual.ExternalReferences);
        Assert.Equal(Diagnostics(expected), Diagnostics(actual));
        Assert.Equal("CS1069", Assert.Single(actual.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)).Id);
    }

    [Fact]
    public async Task Compilation_ParallelSources_StayIsolated()
    {
        var compilations = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(() =>
            VerificationPipeline.CreateCompilation(
                [CSharpSyntaxTree.ParseText($"public sealed class Sample{index} {{ }}")],
                VerificationPipeline.BuildReferences()))));

        for (var index = 0; index < compilations.Length; index++)
        {
            Assert.Empty(compilations[index].GetDiagnostics());
            Assert.Single(compilations[index].SyntaxTrees);
            for (var other = 0; other < compilations.Length; other++)
                Assert.Equal(index == other,
                    compilations[index].GetTypeByMetadataName($"Sample{other}") is not null);
        }
    }

    [Fact]
    public void CompileInMemory_ChangedBodies_UseFreshImagesAndLoadContexts()
    {
        var references = VerificationPipeline.BuildReferences();
        var first = VerificationPipeline.CompileInMemory(
            [("same.cs", "public static class Sample { public static int Value() => 1; }")],
            references, CancellationToken.None);
        var second = VerificationPipeline.CompileInMemory(
            [("same.cs", "public static class Sample { public static int Value() => 2; }")],
            references, CancellationToken.None);
        try
        {
            Assert.Empty(first.Diagnostics);
            Assert.Empty(second.Diagnostics);
            Assert.NotNull(first.Assembly);
            Assert.NotNull(second.Assembly);
            Assert.NotSame(first.LoadContext, second.LoadContext);
            Assert.True(first.LoadContext!.IsCollectible);
            Assert.True(second.LoadContext!.IsCollectible);
            Assert.NotEqual(first.Assembly.ManifestModule.ModuleVersionId,
                second.Assembly.ManifestModule.ModuleVersionId);
            Assert.Equal(1, first.Assembly.GetType("Sample")!.GetMethod("Value")!.Invoke(null, null));
            Assert.Equal(2, second.Assembly.GetType("Sample")!.GetMethod("Value")!.Invoke(null, null));
        }
        finally
        {
            first.LoadContext?.Unload();
            second.LoadContext?.Unload();
        }
    }

    private static object[] Diagnostics(CSharpCompilation compilation) =>
        compilation.GetDiagnostics().Select(diagnostic => (object)(
            diagnostic.Id, diagnostic.Severity,
            diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture),
            diagnostic.Location.GetLineSpan())).ToArray();
}
