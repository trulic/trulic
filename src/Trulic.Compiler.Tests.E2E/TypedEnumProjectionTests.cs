using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public sealed class TypedEnumProjectionTests
{
    // These hand-kept axes bound this cube; they do not enumerate the language.
    // Unlisted receiver forms and deeper aliases are not checked here.
    public static TheoryData<int, string, string, string> Cells()
    {
        var cells = new TheoryData<int, string, string, string>();
        foreach (var depth in new[] { 0, 1, 2 })
        foreach (var route in new[] { "local", "imported" })
        foreach (var root in new[] { "value", "parenthesized", "call", "field" })
        foreach (var spelling in new[] { "text", "text()" })
            cells.Add(depth, route, root, spelling);
        return cells;
    }

    [Fact]
    public void Cube_HasEveryCell()
    {
        var cells = Cells();
        Assert.Equal(48, cells.Count);
        Assert.Equal(48, cells.Select(cell => string.Join("/", cell)).Distinct().Count());
        foreach (var depth in new[] { 0, 1, 2 })
            Assert.Equal(16, cells.Count(cell => (int)cell[0] == depth));
        foreach (var route in new[] { "local", "imported" })
            Assert.Equal(24, cells.Count(cell => (string)cell[1] == route));
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void KnownEnum_UsesTypedProjection_AndPreservesItsAlias(
        int depth, string route, string root, string spelling)
    {
        var declared = depth switch { 0 => "Channel", 1 => "A", _ => "B" };
        const string definitions = "enum Channel { First as \"wire\" }\ntype A: Channel\ntype B: A";
        var receiver = root switch
        {
            "value" => "value",
            "parenthesized" => "(value)",
            "call" => "Make()",
            "field" => "Holder.Sample.Value",
            _ => throw new ArgumentOutOfRangeException(nameof(root))
        };
        var module = TrulicParser.Parse($$"""
            module Probe.TextRoute
            {{(route == "imported" ? "import Probe.TextLibrary" : definitions)}}
            shape Holder {
              Value: {{declared}}
              example Sample { Value: Channel.First }
            }
            pure Make(): {{declared}}
              verify "member" { () == Channel.First }
            { return Channel.First; }
            pure F(): String
              verify "alias" { () == "wire" }
            {
              let value: {{declared}} = Make();
              return {{receiver}}.{{spelling}};
            }
            """);
        IReadOnlyList<ModuleDecl> modules = route == "imported"
            ? [TrulicParser.Parse("module Probe.TextLibrary\n" + definitions), module]
            : [module];
        var fixture = Compile(modules);
        Assert.Equal(new[] { "OfEnum" }, ProjectionCalls(fixture.Compilation));
        AssertResult(fixture.Image, "wire");
    }

    [Theory]
    [InlineData("String", "\"wire\"", "wire", "text")]
    [InlineData("String", "\"wire\"", "wire", "text()")]
    [InlineData("Integer", "42", "42", "text")]
    [InlineData("Integer", "42", "42", "text()")]
    [InlineData("Boolean", "true", "true", "text")]
    [InlineData("Boolean", "true", "true", "text()")]
    public void OtherScalar_UsesObjectProjection_AndPreservesText(
        string type, string literal, string expected, string spelling)
    {
        var module = TrulicParser.Parse($$"""
            module Probe.TextRoute
            pure F(): String
              verify "text" { () == "{{expected}}" }
            {
              let value: {{type}} = {{literal}};
              return value.{{spelling}};
            }
            """);
        var fixture = Compile([module]);
        Assert.Equal(new[] { "Of" }, ProjectionCalls(fixture.Compilation));
        AssertResult(fixture.Image, expected);
    }

    [Fact]
    public void GeneratedEnumText_DoesNotBoxEachCall()
    {
        var module = TrulicParser.Parse("""
            module Probe.TextRoute
            enum Channel { First as "wire" }
            pure F(): String
              verify "alias" { () == "wire" }
            { return Channel.First.text; }
            """);
        var fixture = Compile([module]);
        var context = new AssemblyLoadContext("EnumTextAllocation", isCollectible: true);
        try
        {
            using var stream = new MemoryStream(fixture.Image);
            var assembly = context.LoadFromStream(stream);
            var render = assembly.GetType("Probe.TextRoute.TextRouteFunctions")!
                .GetMethod("F")!.CreateDelegate<Func<string>>();
            for (var index = 0; index < 100; index++) Assert.Equal("wire", render());
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var index = 0; index < 100; index++) _ = render();
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Equal("wire", render());
        }
        finally
        {
            context.Unload();
        }
    }

    private static (CSharpCompilation Compilation, byte[] Image) Compile(IReadOnlyList<ModuleDecl> modules)
    {
        Assert.Empty(Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze(modules).Diagnostics);
        var emitted = modules.SelectMany(module => CSharpEmitter.Emit(module, allModules: modules)).ToList();
        var compilation = CSharpCompilation.Create(
            "TypedEnumProjection_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            RoslynReferences.NrtStrictOptions.WithOptimizationLevel(OptimizationLevel.Release));
        using var stream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, stream, emitted, "enum text projection");
        return (compilation, stream.ToArray());
    }

    private static string[] ProjectionCalls(CSharpCompilation compilation)
    {
        var declaration = compilation.GetTypeByMetadataName("Probe.TextRoute.TextRouteFunctions")!
            .GetMembers("F").OfType<IMethodSymbol>().Single().DeclaringSyntaxReferences.Single().GetSyntax();
        var model = compilation.GetSemanticModel(declaration.SyntaxTree);
        return declaration.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Select(call => model.GetSymbolInfo(call).Symbol).OfType<IMethodSymbol>()
            .Where(method => method.ContainingType.ToDisplayString() == "Trulic.Runtime.TrulicText")
            .Select(method => method.Name).ToArray();
    }

    private static void AssertResult(byte[] image, string expected)
    {
        var context = new AssemblyLoadContext("EnumTextProjection", isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            var assembly = context.LoadFromStream(stream);
            Assert.Equal(expected, assembly.GetType("Probe.TextRoute.TextRouteFunctions")!
                .GetMethod("F")!.Invoke(null, null));
        }
        finally
        {
            context.Unload();
        }
    }
}
