using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for module identity (ADR-0014): folder-derived name composition
/// (<see cref="ModuleIdentityResolver"/>), the <c>module_names</c> config
/// section, deterministic import resolution (#469), and the moved-module
/// unresolved-import hint. The resolver is a pure function of paths and
/// config, so it is exercised with synthetic absolute paths (no disk I/O).
/// </summary>
public class ModuleIdentityTests
{
    private static ModuleDecl Parse(string source) => TrulicParser.Parse(source);

    private static TrulicProjectConfig FolderConfig(string? root, string? prefix) => new(
        new Dictionary<string, string>(),
        new Dictionary<string, ConfigSeverityOverride>(),
        ModuleNames: new ModuleNamesConfig(ModuleNamesMode.Folders, root, prefix));

    private static List<Diagnostic> Codes(IReadOnlyList<ModuleDiagnostic> diagnostics, string code) =>
        diagnostics.Where(d => d.Diagnostic.Code == code).Select(d => d.Diagnostic).ToList();

    // -----------------------------------------------------------------------
    // Config parsing (TRULIC4009)
    // -----------------------------------------------------------------------

    [Fact]
    public void Config_FolderMode_Parses()
    {
        var (config, diagnostics) = TrulicProjectConfigLoader.Parse(
            """{ "module_names": { "mode": "folders", "root": "src/domain", "prefix": "Acme" } }""",
            "trulic.json");

        Assert.Empty(diagnostics);
        Assert.NotNull(config.ModuleNames);
        Assert.Equal(ModuleNamesMode.Folders, config.ModuleNames!.Mode);
        Assert.Equal("src/domain", config.ModuleNames.Root);
        Assert.Equal("Acme", config.ModuleNames.Prefix);
    }

    [Fact]
    public void Config_DeclaredMode_Parses()
    {
        var (config, diagnostics) = TrulicProjectConfigLoader.Parse(
            """{ "module_names": { "mode": "declared" } }""", "trulic.json");

        Assert.Empty(diagnostics);
        Assert.Equal(ModuleNamesMode.Declared, config.ModuleNames!.Mode);
    }

    [Theory]
    [InlineData("""{ "module_names": { "mode": "sideways" } }""")]
    [InlineData("""{ "module_names": { "root": "x" } }""")]
    [InlineData("""{ "module_names": "folders" }""")]
    [InlineData("""{ "module_names": { "mode": "folders", "prefix": "1bad" } }""")]
    [InlineData("""{ "module_names": { "mode": 7 } }""")]
    [InlineData("""{ "module_names": { "mode": "folders", "nope": true } }""")]
    public void Config_InvalidModuleNames_ReportsTRULIC4009(string json)
    {
        var (_, diagnostics) = TrulicProjectConfigLoader.Parse(json, "trulic.json");

        var error = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticCodes.ConfigInvalidModuleNames, error.Code);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
    }

    // -----------------------------------------------------------------------
    // Folder-derived composition
    // -----------------------------------------------------------------------

    [Fact]
    public void Folders_ComposesPrefixFolderSegmentsAndLeaf()
    {
        var module = Parse("module Orders");
        var (derived, diagnostics) = ModuleIdentityResolver.Resolve(
            [module], ["/proj/domain/billing/Orders.trulic"], FolderConfig("domain", "Acme"), "/proj");

        Assert.Empty(diagnostics);
        // prefix + folder segments (verbatim) + declared leaf.
        Assert.Equal("Acme.billing.Orders", derived[0].Name);
    }

    [Fact]
    public void Folders_DottedLeaf_AppendsVerbatim()
    {
        var module = Parse("module pricing.Discounts");
        var (derived, _) = ModuleIdentityResolver.Resolve(
            [module], ["/proj/domain/billing/Discounts.trulic"], FolderConfig("domain", null), "/proj");

        Assert.Equal("billing.pricing.Discounts", derived[0].Name);
    }

    [Fact]
    public void Folders_HyphenMapsToUnderscore_NoCaseNormalization()
    {
        var module = Parse("module Orders");
        var (derived, diagnostics) = ModuleIdentityResolver.Resolve(
            [module], ["/proj/domain/order-flow/Orders.trulic"], FolderConfig("domain", null), "/proj");

        Assert.Empty(diagnostics);
        Assert.Equal("order_flow.Orders", derived[0].Name);
    }

    [Fact]
    public void Folders_FlatRoot_EqualsDeclaredName()
    {
        var module = Parse("module Core");
        var (derived, _) = ModuleIdentityResolver.Resolve(
            [module], ["/proj/domain/Core.trulic"], FolderConfig("domain", null), "/proj");

        Assert.Equal("Core", derived[0].Name);
    }

    [Fact]
    public void Declared_IsPassThrough()
    {
        var module = Parse("module Examples.Core");
        var config = new TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, ConfigSeverityOverride>(),
            ModuleNames: new ModuleNamesConfig(ModuleNamesMode.Declared));

        var (derived, diagnostics) = ModuleIdentityResolver.Resolve(
            [module], ["/proj/whatever/Core.trulic"], config, "/proj");

        Assert.Empty(diagnostics);
        Assert.Same(module, derived[0]);
    }

    [Fact]
    public void Folders_FileOutsideRoot_ReportsTRULIC2071()
    {
        var module = Parse("module Stray");
        var (_, diagnostics) = ModuleIdentityResolver.Resolve(
            [module], ["/proj/elsewhere/Stray.trulic"], FolderConfig("domain", null), "/proj");

        Assert.Single(Codes(diagnostics, DiagnosticCodes.ModuleFileOutsideRoot));
    }

    [Fact]
    public void Folders_UnmappableSegment_ReportsTRULIC2072()
    {
        var module = Parse("module Orders");
        var (_, diagnostics) = ModuleIdentityResolver.Resolve(
            [module], ["/proj/domain/9bad/Orders.trulic"], FolderConfig("domain", null), "/proj");

        Assert.Single(Codes(diagnostics, DiagnosticCodes.UnmappableFolderSegment));
    }

    [Fact]
    public void Folders_SiblingsDifferingByCaseOnly_ReportTRULIC2073()
    {
        var a = Parse("module Orders");
        var b = Parse("module Refunds");
        var (_, diagnostics) = ModuleIdentityResolver.Resolve(
            [a, b],
            ["/proj/domain/Billing/Orders.trulic", "/proj/domain/billing/Refunds.trulic"],
            FolderConfig("domain", null), "/proj");

        Assert.NotEmpty(Codes(diagnostics, DiagnosticCodes.AmbiguousFolderCasing));
    }

    [Fact]
    public void Folders_SiblingsDifferingByHyphenVsUnderscore_ReportTRULIC2073()
    {
        var a = Parse("module Orders");
        var b = Parse("module Refunds");
        var (_, diagnostics) = ModuleIdentityResolver.Resolve(
            [a, b],
            ["/proj/domain/order-flow/Orders.trulic", "/proj/domain/order_flow/Refunds.trulic"],
            FolderConfig("domain", null), "/proj");

        Assert.NotEmpty(Codes(diagnostics, DiagnosticCodes.AmbiguousFolderCasing));
    }

    [Fact]
    public void Folders_FilenameLeafMismatch_IsWarningLint_TRULIC6005()
    {
        var module = Parse("module Orders");
        var (derived, diagnostics) = ModuleIdentityResolver.Resolve(
            [module], ["/proj/domain/invoice.trulic"], FolderConfig("domain", null), "/proj");

        var lint = Assert.Single(Codes(diagnostics, DiagnosticCodes.FilenameDoesNotMatchModuleLeaf));
        Assert.Equal(DiagnosticSeverity.Warning, lint.Severity);
        // The derivation still succeeds — declaration is truth.
        Assert.Equal("Orders", derived[0].Name);
    }

    [Fact]
    public void Folders_DecomposedFilenameStem_MatchesNfcDeclaredLeaf_NoLint()
    {
        // #579: the declared leaf is an NFC-normalized identifier value, but a
        // filesystem returns whatever form it stores — HFS+/APFS hand back the
        // decomposed spelling. Comparing raw would report "Module leaf 'Café'
        // does not match filename 'Café'": two identical-looking names and a
        // fix that renames the file to what it is already called.
        var module = Parse("module Caf\u00e9");
        var (derived, diagnostics) = ModuleIdentityResolver.Resolve(
            [module], ["/proj/domain/Cafe\u0301.trulic"], FolderConfig("domain", null), "/proj");

        Assert.Empty(Codes(diagnostics, DiagnosticCodes.FilenameDoesNotMatchModuleLeaf));
        Assert.Equal("Caf\u00e9", derived[0].Name, StringComparer.Ordinal);
    }

    [Fact]
    public void Folders_GenuinelyDifferentAccentedFilename_StillLints_TRULIC6005()
    {
        // The normalization must not swallow a real mismatch: an unaccented
        // filename is still a different name from the accented leaf.
        var module = Parse("module Caf\u00e9");
        var (_, diagnostics) = ModuleIdentityResolver.Resolve(
            [module], ["/proj/domain/Cafe.trulic"], FolderConfig("domain", null), "/proj");

        var lint = Assert.Single(Codes(diagnostics, DiagnosticCodes.FilenameDoesNotMatchModuleLeaf));
        Assert.Equal(DiagnosticSeverity.Warning, lint.Severity);
        Assert.Contains("Caf\u00e9", lint.Message, StringComparison.Ordinal);
        Assert.Contains("Cafe", lint.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Folders_ExternModule_FollowsIdenticalRule()
    {
        var module = Parse("""
            extern module Security impl "security.impl.cs"

            union Outcome { Ok }
            """);
        var (derived, diagnostics) = ModuleIdentityResolver.Resolve(
            [module], ["/proj/domain/crypto/Security.trulic"], FolderConfig("domain", "Acme"), "/proj");

        Assert.Empty(diagnostics);
        Assert.Equal("Acme.crypto.Security", derived[0].Name);
    }

    // -----------------------------------------------------------------------
    // Deterministic import resolution (#469)
    // -----------------------------------------------------------------------

    private const string ModuleA = "module Test.A\n\nunion T {\n  X\n}\n";
    private const string ModuleC = "module Test.C\n\nimport Test.A { T }\n";
    private const string ModuleB = "module Test.B\n\nimport Test.C { T }\n";

    [Theory]
    [InlineData(0, 1, 2)]
    [InlineData(2, 1, 0)]
    [InlineData(1, 2, 0)]
    public void ExplicitImport_DoesNotResolveReExportedName_RegardlessOfOrder(int i0, int i1, int i2)
    {
        var modules = new[] { Parse(ModuleA), Parse(ModuleC), Parse(ModuleB) };
        var ordered = new[] { modules[i0], modules[i1], modules[i2] };

        var result = SemanticAnalyzer.Analyze(ordered);

        // C legitimately imports T from A (A owns it): no error attributed to C.
        Assert.DoesNotContain(result.ModuleDiagnostics, d =>
            d.ModuleName == "Test.C" && d.Diagnostic.Code == DiagnosticCodes.UnresolvedImport);

        // B imports T from C, but C only RE-EXPORTS T — it does not own it — so
        // the import fails, deterministically, in every processing order (#469).
        var bError = Assert.Single(result.ModuleDiagnostics, d =>
            d.ModuleName == "Test.B" && d.Diagnostic.Code == DiagnosticCodes.UnresolvedImport);
        Assert.Contains("Test.C", bError.Diagnostic.Message, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------
    // Moved-module unresolved-import hint
    // -----------------------------------------------------------------------

    [Fact]
    public void UnresolvedImport_MatchingLeafAndShape_SuggestsMovedModule()
    {
        var moved = Parse("module shipping.Orders\n\nshape Order {\n  Id: String\n}\n");
        var app = Parse("module app\n\nimport billing.Orders { Order }\n");

        var result = SemanticAnalyzer.Analyze([moved, app]);

        var moduleDiag = Assert.Single(result.ModuleDiagnostics, d =>
            d.ModuleName == "app" && d.Diagnostic.Code == DiagnosticCodes.UnresolvedImport);
        var diag = moduleDiag.Diagnostic;
        Assert.NotNull(diag.Help);
        Assert.Contains("shipping.Orders", diag.Help!, StringComparison.Ordinal);
    }

    [Fact]
    public void UnresolvedImport_WildcardWithLeafMatch_SuggestsMovedModule()
    {
        var moved = Parse("module shipping.Orders\n\nshape Order {\n  Id: String\n}\n");
        var app = Parse("module app\n\nimport billing.Orders\n");

        var result = SemanticAnalyzer.Analyze([moved, app]);

        var moduleDiag = Assert.Single(result.ModuleDiagnostics, d =>
            d.ModuleName == "app" && d.Diagnostic.Code == DiagnosticCodes.UnresolvedImport);
        Assert.NotNull(moduleDiag.Diagnostic.Help);
        Assert.Contains("shipping.Orders", moduleDiag.Diagnostic.Help!, StringComparison.Ordinal);
    }

    [Fact]
    public void UnresolvedImport_LeafMatchesButShapeDoesNot_HasNoMovedHint()
    {
        // The candidate shares the leaf 'Orders' but does not declare the
        // explicitly-imported name, so it is not a confident move match.
        var candidate = Parse("module shipping.Orders\n\nshape Invoice {\n  Id: String\n}\n");
        var app = Parse("module app\n\nimport billing.Orders { Order }\n");

        var result = SemanticAnalyzer.Analyze([candidate, app]);

        var moduleDiag = Assert.Single(result.ModuleDiagnostics, d =>
            d.ModuleName == "app" && d.Diagnostic.Code == DiagnosticCodes.UnresolvedImport);
        Assert.Null(moduleDiag.Diagnostic.Help);
    }

    [Fact]
    public void UnresolvedImport_NoLeafMatch_HasNoMovedHint()
    {
        var other = Parse("module shipping.Refunds\n\nshape Refund {\n  Id: String\n}\n");
        var app = Parse("module app\n\nimport billing.Orders { Order }\n");

        var result = SemanticAnalyzer.Analyze([other, app]);

        var moduleDiag = Assert.Single(result.ModuleDiagnostics, d =>
            d.ModuleName == "app" && d.Diagnostic.Code == DiagnosticCodes.UnresolvedImport);
        Assert.Null(moduleDiag.Diagnostic.Help);
    }
}
