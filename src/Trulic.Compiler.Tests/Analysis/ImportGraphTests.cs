using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The module import graph contract (#401): import cycles (including
/// self-import) are a hard error naming the cycle path, cross-import name
/// collisions are a hard error naming both exporting modules (resolved by
/// selective import), and diamond imports dedup without a spurious collision.
/// </summary>
public class ImportGraphTests
{
    private static List<Diagnostic> ByCode(AnalysisResult r, string code) =>
        r.Diagnostics.Where(d => d.Code == code).ToList();

    private static List<ModuleDiagnostic> ByCodeAttributed(AnalysisResult r, string code) =>
        r.ModuleDiagnostics.Where(m => m.Diagnostic.Code == code).ToList();

    // =========================================================================
    // (a) Import cycles
    // =========================================================================

    [Fact]
    public void MutualImport_AlphaToBetaToAlpha_IsAHardError_NamingThePathOnBothFiles()
    {
        var alpha = TrulicParser.Parse("""
            module Alpha

            import Beta

            shape Foo { X: Integer }
            """);
        var beta = TrulicParser.Parse("""
            module Beta

            import Alpha

            shape Bar { Y: Integer }
            """);

        var result = SemanticAnalyzer.Analyze([alpha, beta]);
        var diags = ByCode(result, DiagnosticCodes.ImportCycle);

        // One diagnostic per module in the cycle so both files point at the clash.
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        // The rendered path names both modules and closes back to the start.
        Assert.All(diags, d =>
            Assert.Contains("Alpha → Beta → Alpha", d.Message, StringComparison.Ordinal));

        // Attributed to each module, located at that module's cyclic import (line 3).
        var attributed = ByCodeAttributed(result, DiagnosticCodes.ImportCycle);
        Assert.Contains(attributed, m => m.ModuleName == "Alpha" && m.Diagnostic.Location.Line == 3);
        Assert.Contains(attributed, m => m.ModuleName == "Beta" && m.Diagnostic.Location.Line == 3);
    }

    [Fact]
    public void ThreeModuleCycle_ReportsEveryParticipant()
    {
        // A → B → C → A: every module in the cycle is reported.
        var a = TrulicParser.Parse("module Aaa\n\nimport Bbb\n");
        var b = TrulicParser.Parse("module Bbb\n\nimport Ccc\n");
        var c = TrulicParser.Parse("module Ccc\n\nimport Aaa\n");

        var result = SemanticAnalyzer.Analyze([a, b, c]);
        var diags = ByCode(result, DiagnosticCodes.ImportCycle);

        Assert.Equal(3, diags.Count);
        Assert.All(diags, d =>
            Assert.Contains("Aaa → Bbb → Ccc → Aaa", d.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void MultiCycleScc_EachDiagnosticPathIncludesItsOwnModule()
    {
        // {Ma, Mb, Mc} is ONE SCC containing two simple cycles: Ma↔Mb and Mb↔Mc.
        // Each participant's diagnostic must render a cycle that goes through
        // THAT module — otherwise the error in Mc's file could show "Ma → Mb → Ma",
        // which never mentions Mc and fails to explain why Mc's import is cyclic.
        var a = TrulicParser.Parse("module Ma\n\nimport Mb\n");
        var b = TrulicParser.Parse("module Mb\n\nimport Ma\nimport Mc\n");
        var c = TrulicParser.Parse("module Mc\n\nimport Mb\n");

        var result = SemanticAnalyzer.Analyze([a, b, c]);
        var attributed = ByCodeAttributed(result, DiagnosticCodes.ImportCycle);

        // Exactly one diagnostic per participating module (#401 decision).
        Assert.Equal(3, attributed.Count);
        foreach (var name in new[] { "Ma", "Mb", "Mc" })
        {
            var diag = Assert.Single(attributed, m => m.ModuleName == name).Diagnostic;
            // The rendered cycle path names this module (module names are the only
            // capitalized-M tokens in the message, so a plain Contains is precise).
            Assert.Contains(name, diag.Message, StringComparison.Ordinal);
            // And it is rendered as a cycle edge, not a bare mention.
            Assert.Contains("→", diag.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void CycleDiagnosticLocation_PointsAtTheImportThatLeadsTheRenderedCycle()
    {
        // Mid has two in-SCC out-edges, and its declaration order (Zeta, then
        // Alpha) differs from lexicographic order (Alpha < Zeta). The rendered
        // cycle follows the lexicographic edge (through Alpha), so the diagnostic
        // must be pinned to `import Alpha` — not `import Zeta` (declaration-first),
        // which is not even an edge of the shown cycle.
        var mid = TrulicParser.Parse("""
            module Mid

            import Zeta
            import Alpha
            """);
        var alpha = TrulicParser.Parse("module Alpha\n\nimport Mid\n");
        var zeta = TrulicParser.Parse("module Zeta\n\nimport Mid\n");

        var result = SemanticAnalyzer.Analyze([mid, alpha, zeta]);
        var attributed = ByCodeAttributed(result, DiagnosticCodes.ImportCycle);

        var midDiag = Assert.Single(attributed, m => m.ModuleName == "Mid").Diagnostic;
        // `import Alpha` is on line 4; `import Zeta` is on line 3.
        Assert.Equal(4, midDiag.Location.Line);
        // Location and render agree: Mid's edge on the rendered cycle is Mid → Alpha,
        // and the shown cycle does not go through Zeta at all.
        Assert.Contains("Mid → Alpha", midDiag.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Zeta", midDiag.Message, StringComparison.Ordinal);
    }

    // =========================================================================
    // (b) Self-import
    // =========================================================================

    [Fact]
    public void SelfImport_IsAHardError_WithoutSpuriousDuplicateOrUnresolvedNoise()
    {
        var solo = TrulicParser.Parse("""
            module Solo

            import Solo

            shape Only { X: Integer }
            """);

        var result = SemanticAnalyzer.Analyze([solo]);
        var diags = ByCode(result, DiagnosticCodes.ImportCycle);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Solo → Solo", diag.Message, StringComparison.Ordinal);
        Assert.Equal(3, diag.Location.Line);

        // The cycle diagnostic owns self-import: it must not also spew a
        // duplicate-declaration per self-imported type or an unresolved import.
        Assert.Empty(ByCode(result, DiagnosticCodes.DuplicateDeclaration));
        Assert.Empty(ByCode(result, DiagnosticCodes.UnresolvedImport));
        Assert.Empty(ByCode(result, DiagnosticCodes.CrossImportCollision));
    }

    // =========================================================================
    // (c) Cross-import name collision
    // =========================================================================

    [Fact]
    public void SameNameFromTwoModules_IsAHardError_NamingBothExportingModules()
    {
        var alpha = TrulicParser.Parse("module Alpha\n\nshape Status { Code: Integer }\n");
        var beta = TrulicParser.Parse("module Beta\n\nshape Status { Code: Integer }\n");
        var consumer = TrulicParser.Parse("""
            module Consumer

            import Alpha
            import Beta
            """);

        var result = SemanticAnalyzer.Analyze([alpha, beta, consumer]);
        var diags = ByCode(result, DiagnosticCodes.CrossImportCollision);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Status", diag.Message, StringComparison.Ordinal);
        Assert.Contains("Alpha", diag.Message, StringComparison.Ordinal);
        Assert.Contains("Beta", diag.Message, StringComparison.Ordinal);
        // Located at the later (second) import.
        Assert.Equal(4, diag.Location.Line);

        // A cross-import collision is no longer a generic duplicate declaration.
        Assert.Empty(ByCode(result, DiagnosticCodes.DuplicateDeclaration));
    }

    [Fact]
    public void EveryCollidingName_IsReported_NotJustTheFirst()
    {
        // Both modules export Status AND Money: two distinct collisions.
        var alpha = TrulicParser.Parse(
            "module Alpha\n\nshape Status { C: Integer }\nshape Money { A: Integer }\n");
        var beta = TrulicParser.Parse(
            "module Beta\n\nshape Status { C: Integer }\nshape Money { A: Integer }\n");
        var consumer = TrulicParser.Parse("module Consumer\n\nimport Alpha\nimport Beta\n");

        var result = SemanticAnalyzer.Analyze([alpha, beta, consumer]);
        var diags = ByCode(result, DiagnosticCodes.CrossImportCollision);

        Assert.Equal(2, diags.Count);
        Assert.Contains(diags, d => d.Message.Contains("Status", StringComparison.Ordinal));
        Assert.Contains(diags, d => d.Message.Contains("Money", StringComparison.Ordinal));
    }

    [Fact]
    public void CollidingFunctions_AreAlsoReported()
    {
        var alpha = TrulicParser.Parse("module Alpha\n\npure Clamp(): Integer { return 0; }\n");
        var beta = TrulicParser.Parse("module Beta\n\npure Clamp(): Integer { return 1; }\n");
        var consumer = TrulicParser.Parse("module Consumer\n\nimport Alpha\nimport Beta\n");

        var result = SemanticAnalyzer.Analyze([alpha, beta, consumer]);
        var diag = Assert.Single(ByCode(result, DiagnosticCodes.CrossImportCollision));

        Assert.Contains("Clamp", diag.Message, StringComparison.Ordinal);
        Assert.Contains("Alpha", diag.Message, StringComparison.Ordinal);
        Assert.Contains("Beta", diag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SelectiveImport_ResolvesTheCollision()
    {
        // The sanctioned resolution: each name has exactly one visible source.
        var alpha = TrulicParser.Parse(
            "module Alpha\n\nshape Status { C: Integer }\nshape Aux { A: Integer }\n");
        var beta = TrulicParser.Parse(
            "module Beta\n\nshape Status { C: Integer }\nshape Bux { B: Integer }\n");
        var consumer = TrulicParser.Parse("""
            module Consumer

            import Alpha { Status }
            import Beta { Bux }

            shape Use { S: Status, B: Bux }
            """);

        var result = SemanticAnalyzer.Analyze([alpha, beta, consumer]);

        Assert.Empty(ByCode(result, DiagnosticCodes.CrossImportCollision));
        Assert.Empty(ByCode(result, DiagnosticCodes.DuplicateDeclaration));
    }

    // =========================================================================
    // (d) Diamond imports dedup
    // =========================================================================

    [Fact]
    public void DiamondImport_DedupsCommon_WithoutSpuriousCollisionOrCycle()
    {
        // Top → Left → Common and Top → Right → Common. Two paths reach Common;
        // it must not read as a cycle or a cross-import collision.
        var common = TrulicParser.Parse("module Common\n\nshape Money { Amount: Integer }\n");
        var left = TrulicParser.Parse("""
            module Left

            import Common { Money }

            shape L { M: Money }
            """);
        var right = TrulicParser.Parse("""
            module Right

            import Common { Money }

            shape R { M: Money }
            """);
        var top = TrulicParser.Parse("""
            module Top

            import Left { L }
            import Right { R }

            shape T { A: L, B: R }
            """);

        var result = SemanticAnalyzer.Analyze([common, left, right, top]);

        Assert.Empty(ByCode(result, DiagnosticCodes.ImportCycle));
        Assert.Empty(ByCode(result, DiagnosticCodes.CrossImportCollision));
        Assert.Empty(ByCode(result, DiagnosticCodes.DuplicateDeclaration));
        // The whole diamond compiles clean.
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    // =========================================================================
    // Acyclic control: a plain chain never trips the cycle detector.
    // =========================================================================

    [Fact]
    public void AcyclicChain_ProducesNoCycleDiagnostic()
    {
        var a = TrulicParser.Parse("module Aa\n\nshape T { X: Integer }\n");
        var b = TrulicParser.Parse("module Bb\n\nimport Aa { T }\n\nshape U { X: T }\n");
        var c = TrulicParser.Parse("module Cc\n\nimport Bb { U }\n\nshape V { X: U }\n");

        var result = SemanticAnalyzer.Analyze([a, b, c]);

        Assert.Empty(ByCode(result, DiagnosticCodes.ImportCycle));
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }
}
