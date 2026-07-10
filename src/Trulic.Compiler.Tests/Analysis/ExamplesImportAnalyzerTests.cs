using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for the examples-tier boundary (#277, TRULIC2051): a module outside the
/// <c>Examples.*</c> namespace may not import from it. In-example imports stay
/// legal. The rule keys on the importing module's declared namespace, not on
/// disk path, so these source-only fixtures exercise it faithfully.
/// </summary>
public class ExamplesImportAnalyzerTests
{
    private const string Shared = """
        module Examples.Shared

        type Money: Decimal
          check value >= 0.0 rejects InvalidMoney("Money cannot be negative")
        """;

    private static List<Diagnostic> ExampleImportDiags(IEnumerable<Diagnostic> diagnostics) =>
        diagnostics.Where(d => d.Code == DiagnosticCodes.ExamplesImportRestriction).ToList();

    // -----------------------------------------------------------------------
    // Rejected: non-example importer
    // -----------------------------------------------------------------------

    [Fact]
    public void NonExampleModule_ImportingExamples_IsRejected()
    {
        var shared = TrulicParser.Parse(Shared);
        var app = TrulicParser.Parse("""
            module Acme.Billing

            import Examples.Shared { Money }

            shape Invoice {
              Total: Money
            }
            """);

        var result = SemanticAnalyzer.Analyze([shared, app]);
        var diags = ExampleImportDiags(result.Diagnostics);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        // Message names both the offending importer and the imported example module.
        Assert.Contains("Acme.Billing", diag.Message, StringComparison.Ordinal);
        Assert.Contains("Examples.Shared", diag.Message, StringComparison.Ordinal);
        // Quality bar (#263): the location points at the import, and the help
        // tells the adopter what to do instead.
        Assert.Equal(3, diag.Location.Line);
        Assert.NotNull(diag.Help);
        Assert.Contains("copy the pattern", diag.Help!, StringComparison.Ordinal);
        Assert.Contains("promoted to stdlib", diag.Help!, StringComparison.Ordinal);
        Assert.NotNull(diag.Label);
    }

    [Fact]
    public void AliasedAndTypeListImportForms_AreAlsoRejected()
    {
        var shared = TrulicParser.Parse(Shared);
        var app = TrulicParser.Parse("""
            module Acme.Billing

            import Examples.Shared as S { Money }
            """);

        var result = SemanticAnalyzer.Analyze([shared, app]);

        Assert.Single(ExampleImportDiags(result.Diagnostics));
    }

    [Fact]
    public void EveryOffendingImport_IsReported_NotJustTheFirst()
    {
        // Two illegal imports in one module must both surface.
        var shared = TrulicParser.Parse(Shared);
        var core = TrulicParser.Parse("""
            module Examples.Core

            pure Noop(): Integer { return 0; }
            """);
        var app = TrulicParser.Parse("""
            module Acme.Billing

            import Examples.Shared { Money }
            import Examples.Core { Noop }
            """);

        var result = SemanticAnalyzer.Analyze([shared, core, app]);

        Assert.Equal(2, ExampleImportDiags(result.Diagnostics).Count);
    }

    // -----------------------------------------------------------------------
    // Accepted: in-example imports and non-example targets
    // -----------------------------------------------------------------------

    [Fact]
    public void ExampleModule_ImportingExamples_IsAllowed()
    {
        var shared = TrulicParser.Parse(Shared);
        var core = TrulicParser.Parse("""
            module Examples.Core

            import Examples.Shared { Money }

            shape Order {
              Total: Money
            }
            """);

        var result = SemanticAnalyzer.Analyze([shared, core]);

        Assert.Empty(ExampleImportDiags(result.Diagnostics));
    }

    [Fact]
    public void NonExampleImport_IsNotFlagged()
    {
        // Only the Examples.* prefix is restricted; ordinary cross-module
        // imports must not trip the rule.
        var lib = TrulicParser.Parse("""
            module Acme.Lib

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("negative")
            """);
        var app = TrulicParser.Parse("""
            module Acme.Billing

            import Acme.Lib { Money }
            """);

        var result = SemanticAnalyzer.Analyze([lib, app]);

        Assert.Empty(ExampleImportDiags(result.Diagnostics));
    }

    [Fact]
    public void ImportingNonexistentExample_IsLeftToUnresolvedImport()
    {
        // A non-example importing an Examples.* module that doesn't exist must
        // NOT draw TRULIC2051 — TRULIC2009 (unresolved import) already covers
        // the broken line, and double-reporting it would be noise.
        var app = TrulicParser.Parse("""
            module Acme.Billing

            import Examples.Ghost { Money }
            """);

        var result = SemanticAnalyzer.Analyze([app]);

        Assert.Empty(ExampleImportDiags(result.Diagnostics));
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    [Fact]
    public void Analyzer_DirectCall_FlagsOnlyTheCrossTierImport()
    {
        var shared = TrulicParser.Parse(Shared);
        var app = TrulicParser.Parse("""
            module Acme.Billing

            import Examples.Shared { Money }
            """);

        var diags = ExamplesImportAnalyzer.Analyze([shared, app]);

        var diag = Assert.Single(diags);
        Assert.Equal("Acme.Billing", diag.ModuleName);
        Assert.Equal(DiagnosticCodes.ExamplesImportRestriction, diag.Diagnostic.Code);
    }
}
