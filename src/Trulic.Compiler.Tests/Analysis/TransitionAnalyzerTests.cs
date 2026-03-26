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
}
