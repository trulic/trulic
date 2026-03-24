using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Integration;

/// <summary>
/// Tests for semantic analysis error reporting with specific diagnostic codes.
/// </summary>
public class DiagnosticsTests
{
    private IReadOnlyList<Diagnostic> AnalyzeSource(params string[] sources)
    {
        var modules = sources.Select(s => TrulicParser.Parse(s)).ToList();
        var analyzer = new SemanticAnalyzer();
        var result = analyzer.Analyze(modules);
        return result.Diagnostics;
    }

    // =========================================================================
    // TRULIC2001 - Undefined type reference
    // =========================================================================

    [Fact]
    public void UndefinedType_ProducesTRULIC2001()
    {
        var source = """
            module Test.UndefinedType

            shape Order {
              Id: String
              Total: NonExistentType
            }
            """;
        var diagnostics = AnalyzeSource(source);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UndefinedType);
    }

    // =========================================================================
    // TRULIC2003 - Duplicate declaration
    // =========================================================================

    [Fact]
    public void DuplicateDeclaration_ProducesTRULIC2003()
    {
        var source = """
            module Test.Duplicate

            type Age: Integer
            type Age: String
            """;
        var diagnostics = AnalyzeSource(source);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.DuplicateDeclaration);
    }

    // =========================================================================
    // TRULIC2005 - Trait not satisfied
    // =========================================================================

    [Fact]
    public void TraitNotSatisfied_ProducesTRULIC2005()
    {
        var source = """
            module Test.TraitUnsatisfied

            trait Billable {
              Total: Decimal
            }

            shape Order : Billable {
              Id: String
            }
            """;
        var diagnostics = AnalyzeSource(source);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.TraitNotSatisfied);
    }

    // =========================================================================
    // TRULIC2008 - Invalid capability
    // =========================================================================

    [Fact]
    public void InvalidCapability_ProducesTRULIC2008()
    {
        var source = """
            module Test.InvalidCap

            contextual DoWork(input: String): String
              using [NotARealCapability]
            {
              return input
            }
            """;
        var diagnostics = AnalyzeSource(source);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.InvalidCapability);
    }

    // =========================================================================
    // TRULIC3001 - Missing happy-path verification
    // =========================================================================

    [Fact]
    public void MissingHappyPathVerification_ProducesTRULIC3001()
    {
        var source = """
            module Test.MissingVerify

            pure Process(input: String): String
              rejects ProcessError
            {
              return input
            }

            error ProcessError {
              Invalid(Reason: String)
            }
            """;
        var diagnostics = AnalyzeSource(source);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
    }

    // =========================================================================
    // TRULIC3004 - Closed rejection set violation
    // =========================================================================

    [Fact]
    public void ClosedRejectionSetViolation_ProducesTRULIC3004()
    {
        var source = """
            module Test.ClosedRejection

            error OrderError {
              InvalidAmount(Amount: Decimal)
            }

            error OtherError {
              Unknown(Reason: String)
            }

            pure ValidateOrder(amount: Decimal): Decimal
              rejects OrderError
            {
              if amount <= 0.0 {
                reject OtherError.Unknown("bad")
              }
              return amount
            }
            """;
        var diagnostics = AnalyzeSource(source);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.ClosedRejectionSetViolation);
    }

    // =========================================================================
    // Unresolved import
    // =========================================================================

    [Fact]
    public void UnresolvedImport_ProducesTRULIC2009()
    {
        var source = """
            module Test.BadImport

            import NonExistent.Module as NE {
              types: [Foo]
            }
            """;
        var diagnostics = AnalyzeSource(source);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.UnresolvedImport);
    }

    // =========================================================================
    // No errors for valid input
    // =========================================================================

    [Fact]
    public void ValidModule_ProducesNoErrors()
    {
        var source = """
            module Test.Valid

            type Amount: Decimal
              check value >= 0.0 rejects InvalidAmount("Amount cannot be negative")

            shape Item {
              Name: String
              Amount: Amount
            }
            """;
        var diagnostics = AnalyzeSource(source);
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Empty(errors);
    }

    // =========================================================================
    // Diagnostics have correct severity
    // =========================================================================

    [Fact]
    public void Diagnostics_HaveErrorSeverity()
    {
        var source = """
            module Test.Severity

            shape Broken {
              Id: String
              Data: CompletelyMadeUp
            }
            """;
        var diagnostics = AnalyzeSource(source);
        var errorDiags = diagnostics.Where(d => d.Code == DiagnosticCodes.UndefinedType).ToList();
        Assert.NotEmpty(errorDiags);
        Assert.All(errorDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
    }

    // =========================================================================
    // Multiple errors in one module
    // =========================================================================

    [Fact]
    public void MultipleErrors_AllReported()
    {
        var source = """
            module Test.MultiError

            shape A {
              X: UnknownType1
              Y: UnknownType2
            }
            """;
        var diagnostics = AnalyzeSource(source);
        var undefinedErrors = diagnostics
            .Where(d => d.Code == DiagnosticCodes.UndefinedType)
            .ToList();
        Assert.True(undefinedErrors.Count >= 2,
            $"Expected at least 2 undefined type errors, got {undefinedErrors.Count}");
    }
}
