using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class TransitionAnalyzerTests
{
    private static (ShapeDecl Shape, SymbolTable Symbols) ParseShapeWithUnion(string source)
    {
        var module = TrulicParser.Parse(source);
        var symbols = new SymbolTable(module.Name);
        symbols.Register(module);
        var shape = module.Declarations.OfType<ShapeDecl>().First(s => s.Transitions is not null);
        return (shape, symbols);
    }

    [Fact]
    public void Exhaustive_NoWarnings()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Draft
              Active
            }
            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
                Deactivate() {
                  Active => Draft
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionNotExhaustive);
    }

    [Fact]
    public void MissingVariant_ProducesWarning()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Draft
              Active
              Archived
            }
            shape Order {
              Status: Status
              transitions on Status {
                Activate() {
                  Draft => Active
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        var warning = diags.FirstOrDefault(d => d.Code == DiagnosticCodes.TransitionNotExhaustive);
        Assert.NotNull(warning);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
    }

    [Fact]
    public void BracketedMultiSource_CoversAll_NoWarnings()
    {
        var (shape, symbols) = ParseShapeWithUnion("""
            module Test.Trans
            union Status {
              Draft
              Active
            }
            shape Order {
              Status: Status
              transitions on Status {
                Reset() {
                  [Draft, Active] => Draft
                }
              }
            }
            """);
        var diags = TransitionAnalyzer.CheckExhaustiveness(shape, symbols);
        Assert.DoesNotContain(diags, d => d.Code == DiagnosticCodes.TransitionNotExhaustive);
    }

    // =========================================================================
    // v0.3 — Decision table exhaustiveness analysis
    // =========================================================================

    [Fact(Skip = "Requires v0.3: decision table exhaustiveness analysis")]
    public void Table_BooleanDomain_AllCovered_NoWarnings()
    {
        var module = TrulicParser.Parse("""
            module Test.Tables

            pure Classify(active: Boolean, premium: Boolean): String {
              return table (active, premium) {
                (true,  true)  => "VIP"
                (true,  false) => "Regular"
                (false, true)  => "Dormant VIP"
                (false, false) => "Inactive"
              };
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveTable);
    }

    [Fact(Skip = "Requires v0.3: decision table exhaustiveness analysis")]
    public void Table_BooleanDomain_MissingCase_ProducesTRULIC2014()
    {
        var module = TrulicParser.Parse("""
            module Test.Tables

            pure Classify(active: Boolean, premium: Boolean): String {
              return table (active, premium) {
                (true,  true)  => "VIP"
                (true,  false) => "Regular"
                (false, true)  => "Dormant VIP"
              };
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.NonExhaustiveTable);
    }

    [Fact(Skip = "Requires v0.3: decision table reachability analysis")]
    public void Table_ShadowedRow_ProducesTRULIC2013()
    {
        var module = TrulicParser.Parse("""
            module Test.Tables

            pure Classify(amount: Decimal): String {
              return table (amount) {
                (_)        => "default"
                (> 100.00) => "high"
              };
            }
            """);

        var result = SemanticAnalyzer.Analyze([module]);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCodes.UnreachableTableRow);
    }
}
