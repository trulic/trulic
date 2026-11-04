using System.Text.Json;
using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public sealed class PrivateDocumentationTests
{
    private static readonly ModuleDecl[] Modules =
    [
        TrulicParser.Parse("""
            extern module Docs.Host impl "Host.impl.cs"
            extern Internal(n: Integer): Integer because "host primitive"
            public extern Public(n: Integer): Integer because "host API"
              verify "host vector" { (1) == 1 }
            """),
        TrulicParser.Parse("""
            module Docs.Private
            private type A: Integer
            private trait T { Value: Integer }
            private union U { One }
            private enum E { One }
            private error F { Bad }
            private shape S { Value: Integer }
            private entity R { Id: Uuid }
            private pure H(n: Integer): Integer { return n; }
            shape PublicS: T { Value: Integer }
            """),
    ];

    [Fact]
    public void EveryVisibility_HasExactMappingAndCounts()
    {
        var mapping = Enum.GetValues<Visibility>().Select(v =>
            (v, v.IsImportable(), v.EmitsPublic(), v.CSharpAccessibility(), v.DocName())).ToArray();
        Assert.Equal(new[] {
            (Visibility.Public, true, true, "public", "public"),
            (Visibility.Internal, true, false, "internal", "internal"),
            (Visibility.Private, false, false, "internal", "private"),
        }, mapping);
        Assert.Equal((3, 2, 1), (mapping.Length, mapping.Count(v => v.Item2), mapping.Count(v => v.Item3)));
    }

    [Fact]
    public void PrivateModifier_MovesNoExecutableHashForAnyPermittedDeclarationKind()
    {
        var declarations = Modules[1].Declarations;
        Assert.Equal(9, declarations.Count);
        foreach (var declaration in declarations)
        {
            var clone = Assert.IsAssignableFrom<AstNode>(declaration.GetType().GetMethod("<Clone>$")!.Invoke(declaration, null));
            var property = clone.GetType().GetProperty("Visibility")!;
            property.SetValue(clone, Visibility.Public);
            var publicHash = LogicHasher.NodeHash(clone);
            property.SetValue(clone, Visibility.Private);
            Assert.Equal(publicHash, LogicHasher.NodeHash(clone));
        }
    }

    [Fact]
    public void PrivateDiagnostics_AreLockedInTheirActualBand()
    {
        var codes = new[] { Trulic.Compiler.Diagnostics.DiagnosticCodes.PrivateDeclarationImported,
            Trulic.Compiler.Diagnostics.DiagnosticCodes.InconsistentVisibility };
        Assert.Equal(new[] { "TRULIC2176", "TRULIC2177" }, codes);
        Assert.Equal(new[] { false, false }, codes.Select(code =>
            Trulic.Compiler.Config.ConfigSeverityPolicy.ConfigSeverityPolicyFunctions.IsOverridable(
                int.Parse(code.AsSpan(6, 1), System.Globalization.CultureInfo.InvariantCulture), code)));
    }

    [Theory]
    [InlineData("public", 1, true)]
    [InlineData("public", 0, false)]
    [InlineData("private", 0, true)]
    [InlineData("private", 1, false)]
    [InlineData("internal", 0, false)]
    public void Schema_OwnRowRequirementMatchesVisibility(string visibility, int required, bool expected)
    {
        var schema = Json.Schema.JsonSchema.FromText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "spec/doc-artifact.schema.json")));
        var json = System.Text.Json.Nodes.JsonNode.Parse(DocumentationJsonEmitter.Emit(Modules, SemanticAnalyzer.Analyze(Modules)))!;
        var function = json["modules"]![1]!["functions"]![0]!;
        function["visibility"] = visibility;
        function["obligations"]!["requiredHappyPaths"] = required;
        function["obligations"]!["happyPaths"] = required;
        Assert.Equal(expected, schema.Evaluate(json).IsValid);
    }

    [Fact]
    public void PrivatePages_AndJsonPreserveEveryDeclarationAndVisibility()
    {
        var declaredTypes = Modules.SelectMany(module => module.Declarations).Select(d => d.GetType())
            .Distinct().OrderBy(type => type.FullName, StringComparer.Ordinal).ToArray();
        var population = typeof(AstNode).Assembly.GetTypes().Where(type => type.IsSubclassOf(typeof(AstNode))
            && type.GetProperty("Visibility")?.PropertyType == typeof(Visibility))
            .OrderBy(type => type.FullName, StringComparer.Ordinal).ToArray();
        Assert.Equal(8, population.Length);
        Assert.Equal(population, declaredTypes);
        var analysis = SemanticAnalyzer.Analyze(Modules);
        Assert.Empty(analysis.Diagnostics);
        var json = DocumentationJsonEmitter.Emit(Modules, analysis);
        DocArtifactSchemaTests.AssertConformsToSchema(json);
        GoldenFile.AssertMatches(Path.Combine(GoldenFile.RepoRoot(), "src/Trulic.Compiler.Tests/CodeGen/Fixtures/private.doc.json"), json, "Private JSON artifact drift.");
        var pages = Modules.Select(module => new HtmlDocPage("m-" + module.Name, module.Name,
            DocumentationMarkdownEmitter.Emit(module), module.Name)).ToArray();
        foreach (var page in pages)
            GoldenFile.AssertMatches(Path.Combine(GoldenFile.RepoRoot(), "src/Trulic.Compiler.Tests/CodeGen/Fixtures/" + page.Module + ".md"), page.Markdown, "Private Markdown page drift.");
        var html = DocumentationHtmlEmitter.Emit(Modules, pages, null, "");
        var anchors = Regex.Matches(html, "<div class=\"decl\" id=\"([^\"]+)\"")
            .Select(match => match.Groups[1].Value).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "d-Docs.Host.Internal", "d-Docs.Host.Public", "d-Docs.Private.A", "d-Docs.Private.E", "d-Docs.Private.F", "d-Docs.Private.H", "d-Docs.Private.PublicS", "d-Docs.Private.R", "d-Docs.Private.S", "d-Docs.Private.T", "d-Docs.Private.U" }, anchors);
        Assert.Equal(anchors.Length, anchors.Distinct(StringComparer.Ordinal).Count());
        using var document = JsonDocument.Parse(json);
        var visibilities = document.RootElement.GetProperty("modules").EnumerateArray()
            .SelectMany(module => new[] { "types", "traits", "unions", "enums", "errors", "shapes", "entities", "functions" }
                .SelectMany(family => module.GetProperty(family).EnumerateArray()
                    .Select(declaration => declaration.GetProperty("visibility").GetString()))).ToArray();
        Assert.Equal((11, 2, 1, 8), (visibilities.Length, visibilities.Count(v => v == "public"),
            visibilities.Count(v => v == "internal"), visibilities.Count(v => v == "private")));
    }
}
