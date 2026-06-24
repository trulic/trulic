using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="FacadeRejectionAnalyzer"/> (TRULIC2058): an error union
/// used as an input-binding facade rejection type must not declare its own
/// <c>InvalidInput</c> variant — that name is reserved for the compiler-injected
/// validation-failure variant.
/// </summary>
public class FacadeRejectionAnalyzerTests
{
    private static System.Collections.Generic.IReadOnlyList<Diagnostic> Analyze(string src)
    {
        var module = TrulicParser.Parse(src);
        return FacadeRejectionAnalyzer.Analyze(module, [module]);
    }

    [Fact]
    public void FacadeRejectionUnion_DeclaringInvalidInput_ProducesTRULIC2058()
    {
        var d = Analyze("""
            module App.Orders

            type Amount: Decimal
              check value > 0.0 rejects InvalidAmount("must be positive")

            error OrderError {
              TooLow
              InvalidInput(Field: String)
            }

            pure Process(amount: Amount): Boolean
              rejects OrderError
            {
              return true;
            }
            """);

        var hit = Assert.Single(d, x => x.Code == DiagnosticCodes.ReservedInvalidInputVariant);
        Assert.Equal(DiagnosticSeverity.Error, hit.Severity);
        Assert.Contains("OrderError", hit.Message);
        Assert.Contains("InvalidInput", hit.Message);
        Assert.True(hit.Location.Line > 0);
    }

    [Fact]
    public void FacadeRejectionUnion_WithoutInvalidInput_NoDiagnostic()
    {
        var d = Analyze("""
            module App.Orders

            type Amount: Decimal
              check value > 0.0 rejects InvalidAmount("must be positive")

            error OrderError {
              TooLow
            }

            pure Process(amount: Amount): Boolean
              rejects OrderError
            {
              return true;
            }
            """);

        Assert.DoesNotContain(d, x => x.Code == DiagnosticCodes.ReservedInvalidInputVariant);
    }

    [Fact]
    public void UnionDeclaringInvalidInput_ButNotAFacadeRejection_NoDiagnostic()
    {
        // The param alias has no checks, so the facade emits no validation and
        // never constructs InvalidInput — the name is not reserved here.
        var d = Analyze("""
            module App.Orders

            type Amount: Decimal

            error OrderError {
              TooLow
              InvalidInput(Field: String)
            }

            pure Process(amount: Amount): Boolean
              rejects OrderError
            {
              return true;
            }
            """);

        Assert.DoesNotContain(d, x => x.Code == DiagnosticCodes.ReservedInvalidInputVariant);
    }
}
