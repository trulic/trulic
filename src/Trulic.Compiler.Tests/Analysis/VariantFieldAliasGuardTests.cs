using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class VariantFieldAliasGuardTests
{
    public static IEnumerable<object[]> ParameterScopes()
    {
        foreach (var route in new[] { "owner", "caller", "both" })
        foreach (var hidden in new[] { false, true })
        foreach (var reverse in new[] { false, true })
            yield return [route, hidden, reverse];
    }

    [Theory]
    [MemberData(nameof(ParameterScopes))]
    public void TypeParameterPayload_SkipsBothAliasGuards(string route, bool hidden, bool reverse)
    {
        var imports = reverse ? "import Audit.Text\nimport Audit.Number" : "import Audit.Number\nimport Audit.Text";
        var ownerImports = route == "caller" ? "" : imports;
        var callerImports = route == "owner" ? "" : imports;
        var rightBase = route == "owner" ? "Integer" : "String";
        var modules = new[] {
            $"module Audit.Number\n{(hidden ? "private " : "")}type Item: Integer",
            $"module Audit.Text\n{(hidden ? "private " : "")}type Item: {rightBase}",
            $"module Audit.Owner\n{ownerImports}\nunion Envelope<Item> {{ Added(Value: Item) }}",
            $"module Audit.Use\nimport Audit.Owner\n{callerImports}"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Equal(Enumerable.Repeat("TRULIC2082", hidden ? 0 : route == "both" ? 2 : 1),
            SemanticAnalyzer.Analyze(modules).Diagnostics.Select(d => d.Code));
        var analysis = ModuleAnalysis.Build(modules[3], modules);
        AssertParameter(analysis, modules[2]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TypeParameterPayload_KeepsAnAliasFieldGuarded(bool hidden, bool reverse)
    {
        var imports = reverse ? "import Audit.Text\nimport Audit.Number" : "import Audit.Number\nimport Audit.Text";
        var modules = new[] {
            $"module Audit.Number\n{(hidden ? "private " : "")}type Item: Integer\ntype Limited: Integer check value >= 0 rejects TooLow(\"too low\")",
            $"module Audit.Text\n{(hidden ? "private " : "")}type Item: Integer\ntype Limited: Integer check value < 0 rejects TooHigh(\"too high\")",
            $"module Audit.Owner\n{imports}\nunion Envelope<Item> {{ Added(Value: Item, Alias: Limited) }}",
            "module Audit.Use\nimport Audit.Owner"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Equal(Enumerable.Repeat("TRULIC2082", hidden ? 1 : 2), SemanticAnalyzer.Analyze(modules).Diagnostics.Select(d => d.Code));
        var analysis = ModuleAnalysis.Build(modules[3], modules);
        var field = modules[2].Declarations.OfType<UnionDecl>().Single().Variants.Single().Fields[1].Type;
        Assert.Equal(new BoundTypeIdentity.Declared(reverse ? "Audit.Text" : "Audit.Number", "Limited"), analysis.BindType(field)?.Identity);
        Assert.IsType<TypeAliasDecl>(analysis.DeclarationOf(analysis.BindType(field)!)!.Declaration);
        AssertRefusedAlias(analysis);
        AssertParameter(analysis, modules[2]);
    }

    private static IEnumerable<string> NonAliasKinds() => [
        "shape Item { V: Integer }", "entity Item { Id: Uuid }", "union Item { One }",
        "enum Item { One }", "trait Item { V: Integer }", "error Item { Bad }"
    ];

    public static IEnumerable<object[]> MixedRecoveryKinds()
    {
        foreach (var declaration in NonAliasKinds())
        foreach (var hidden in new[] { false, true })
        foreach (var reverse in new[] { false, true })
            yield return [declaration, hidden, reverse];
    }

    [Theory]
    [MemberData(nameof(MixedRecoveryKinds))]
    public void ContestedPayload_RefusesBothRecoveryKinds(string declaration, bool hidden, bool reverse)
    {
        var imports = reverse ? "import Audit.Text\nimport Audit.Number" : "import Audit.Number\nimport Audit.Text";
        var modules = new[] {
            $"module Audit.Number\n{(hidden ? "private " : "")}type Item: Integer",
            $"module Audit.Text\n{(hidden ? "private " : "")}{declaration}",
            $"module Audit.Owner\n{imports}\nunion Envelope<T> {{ Added(Value: Item) }}",
            "module Audit.Use\nimport Audit.Owner"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Equal([hidden ? "TRULIC2176" : "TRULIC2082"], SemanticAnalyzer.Analyze(modules).Diagnostics.Select(d => d.Code));
        var analysis = ModuleAnalysis.Build(modules[3], modules);
        var field = modules[2].Declarations.OfType<UnionDecl>().Single().Variants.Single().Fields.Single().Type;
        var bound = analysis.BindType(field)!;
        Assert.Equal(new BoundTypeIdentity.Declared(reverse ? "Audit.Text" : "Audit.Number", "Item"), bound.Identity);
        Assert.Equal(!reverse, analysis.DeclarationOf(bound)!.Declaration is TypeAliasDecl);
        Assert.True(VariantDomains.ResolveTypeOwnership(modules[2], "Item", UfcsRewriter.BuildModuleLookup(modules)).IsContested);
        Assert.Equal(((string?)null, (string?)null),
            (analysis.MemberBaseTypeName("Added", "Value"), analysis.MemberDeclaredTypeRef("Added", "Value")?.Name));
        Assert.Empty(analysis.MemberAliasChecks("Added", "Value"));
    }

    public static IEnumerable<object[]> NonAliasDeclarations()
    {
        foreach (var declaration in NonAliasKinds())
        foreach (var first in new[] { "Audit.Owner", "Audit.Number", "Audit.Text" })
        foreach (var second in new[] { "Audit.Owner", "Audit.Number", "Audit.Text" }.Where(m => m != first))
        {
            var third = new[] { "Audit.Owner", "Audit.Number", "Audit.Text" }.Single(m => m != first && m != second);
            yield return [declaration, $"import {first}\nimport {second}\nimport {third}"];
        }
    }

    [Theory]
    [MemberData(nameof(NonAliasDeclarations))]
    public void NonAliasPayload_SkipsTheCallerGuard(string declaration, string imports)
    {
        var modules = new[] {
            "module Audit.Number\ntype Item: Integer\ntype Limited: Integer",
            "module Audit.Text\ntype Item: String\ntype Limited: String",
            $"module Audit.Owner\n{declaration}\ntype Limited: Integer check value >= 0 rejects TooLow(\"too low\")\nunion Envelope<T> {{ Added(Value: Item, Alias: Limited) }}",
            $"module Audit.Use\n{imports}"
        }.Select(TrulicParser.Parse).ToList();
        Assert.Equal(Enumerable.Repeat("TRULIC2082", 4), SemanticAnalyzer.Analyze(modules).Diagnostics.Select(d => d.Code));
        var analysis = ModuleAnalysis.Build(modules[3], modules);
        var envelope = modules[2].Declarations.OfType<UnionDecl>().Single(u => u.Name == "Envelope");
        var bound = analysis.BindType(envelope.Variants.Single().Fields[0].Type)!;
        Assert.Equal(new BoundTypeIdentity.Declared("Audit.Owner", "Item"), bound.Identity);
        Assert.IsNotType<TypeAliasDecl>(analysis.DeclarationOf(bound)!.Declaration);
        AssertRefusedAlias(analysis);
        var baseName = imports.StartsWith("import Audit.Owner\n", StringComparison.Ordinal) ? "Item" : "Audit.Owner.Item";
        Assert.Equal((baseName, "Item"), (analysis.MemberBaseTypeName("Added", "Value"), analysis.MemberDeclaredTypeRef("Added", "Value")?.Name));
        Assert.Empty(analysis.MemberAliasChecks("Added", "Value"));
    }

    private static void AssertParameter(ModuleAnalysis analysis, ModuleDecl owner)
    {
        var field = owner.Declarations.OfType<UnionDecl>().Single().Variants.Single().Fields[0].Type;
        Assert.True(analysis.IsTypeParameter(field));
        Assert.Equal(new BoundTypeIdentity.TypeParameter("Audit.Owner", "Envelope", "Item"), analysis.BindType(field)?.Identity);
        Assert.Equal(("Item", "Item"), (analysis.MemberBaseTypeName("Added", "Value"), analysis.MemberDeclaredTypeRef("Added", "Value")?.Name));
        Assert.Empty(analysis.MemberAliasChecks("Added", "Value"));
    }

    private static void AssertRefusedAlias(ModuleAnalysis analysis)
    {
        Assert.Equal(((string?)null, (string?)null), (analysis.MemberBaseTypeName("Added", "Alias"), analysis.MemberDeclaredTypeRef("Added", "Alias")?.Name));
        Assert.Empty(analysis.MemberAliasChecks("Added", "Alias"));
    }
}
