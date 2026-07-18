using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Tests for <see cref="VariantConstructionAnalyzer"/> (ADR-0013, TRULIC2067):
/// a union/error variant with two or more payload fields must be constructed by
/// named record, not positionally.
/// </summary>
public class VariantConstructionAnalyzerTests
{
    private static List<Diagnostic> Analyze(string source) =>
        VariantConstructionAnalyzer.Analyze(TrulicParser.Parse(source)).ToList();

    private const string Errors = """
        error OrderError {
          InvalidPayment(Expected: Integer, Received: Integer)
          NotFound
          Wrapped(Inner: Integer)
        }
        """;

    [Fact]
    public void PositionalConstruction_AtTwoFields_IsRejected_WithTRULIC2067()
    {
        var diags = Analyze($$"""
            module Test
            {{Errors}}
            pure Pay(n: Integer): Integer
              rejects OrderError
              check n > 0 rejects OrderError.InvalidPayment(10, 20)
            {
              return n;
            }
            """);

        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("InvalidPayment", d.Message);
        Assert.Contains("2 payload fields", d.Message);
        // The error locates the offending call, not the declaration.
        Assert.True(d.Location.Line > 1);
    }

    [Fact]
    public void NamedRecordConstruction_AtTwoFields_IsAccepted()
    {
        var diags = Analyze($$"""
            module Test
            {{Errors}}
            pure Pay(n: Integer): Integer
              rejects OrderError
              check n > 0 rejects OrderError.InvalidPayment { Expected: 10, Received: 20 }
            {
              return n;
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void PositionalConstruction_AtOneField_IsAccepted()
    {
        var diags = Analyze($$"""
            module Test
            {{Errors}}
            pure Pay(n: Integer): Integer
              rejects OrderError
              check n > 0 rejects OrderError.Wrapped(10)
            {
              return n;
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ZeroFieldVariant_ReferencedBare_IsAccepted()
    {
        var diags = Analyze($$"""
            module Test
            {{Errors}}
            pure Pay(n: Integer): Integer
              rejects OrderError
              check n > 0 rejects OrderError.NotFound
            {
              return n;
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void EveryPositionalSite_IsReported_NotJustTheFirst()
    {
        var diags = Analyze($$"""
            module Test
            {{Errors}}
            pure Pay(n: Integer): Integer
              rejects OrderError
              check n > 0 rejects OrderError.InvalidPayment(1, 2)
              check n < 100 rejects OrderError.InvalidPayment(3, 4)
            {
              return n;
            }
            """);
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code));
    }

    [Fact]
    public void PositionalUnionConstruction_AtTwoFields_IsRejected()
    {
        var diags = Analyze("""
            module Test
            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }
            pure Make(n: Integer): Shape {
              return Shape.Rect(n, n);
            }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code);
        Assert.Contains("Rect", d.Message);
    }

    [Fact]
    public void AmbiguousBareVariantName_IsNotFlagged()
    {
        // Two unions each declare a >=2-field variant named `Pair`; a bare
        // `Pair(...)` cannot be resolved unambiguously, so the analyzer leaves it
        // to the type checker rather than guessing.
        var diags = Analyze("""
            module Test
            union A { Pair(X: Integer, Y: Integer) }
            union B { Pair(P: Integer, Q: Integer) }
            pure Make(n: Integer): A {
              return Pair(n, n);
            }
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void PositionalConstruction_InProjectionAndExample_IsReported()
    {
        var diags = Analyze("""
            module Test
            union Ev {
              Seen(Who: Integer, When: Integer)
            }
            shape Order {
              Total: Integer
              example Big { Total: 100 }
            }
            pure Emit(n: Integer): Ev {
              return Ev.Seen(n, n);
            }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code);
    }

    [Fact]
    public void ImportedVariant_ConstructedPositionally_IsRejected()
    {
        // ADR-0013 covers every VISIBLE variant: an imported ≥2-field variant
        // constructed positionally must still be flagged.
        var provider = TrulicParser.Parse("""
            module Lib.Errors
            error LibError {
              TwoField(A: Integer, B: Integer)
            }
            """);
        var consumer = TrulicParser.Parse("""
            module App
            import Lib.Errors { LibError }
            pure Use(n: Integer): Integer
              rejects LibError
              check n > 0 rejects LibError.TwoField(1, 2)
            {
              return n;
            }
            """);

        var diags = VariantConstructionAnalyzer.Analyze(consumer, new[] { provider }).ToList();
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code);
        Assert.Contains("TwoField", d.Message);
    }

    [Fact]
    public void ImportedVariant_WithoutImportContext_IsNotResolved()
    {
        // A single-file compile fix has no imported modules; the local index
        // cannot resolve the imported variant, so nothing is collected (the
        // full-context analyzer still flags it — see the test above).
        var consumer = TrulicParser.Parse("""
            module App
            import Lib.Errors { LibError }
            pure Use(n: Integer): Integer
              rejects LibError
              check n > 0 rejects LibError.TwoField(1, 2)
            {
              return n;
            }
            """);
        Assert.Empty(VariantConstructionAnalyzer.CollectSites(consumer));
    }

    [Fact]
    public void PositionalDestructure_InMatchPattern_AtTwoFields_IsRejected()
    {
        // A match arm that destructures a >=2-field variant positionally is the
        // mirror-image swap bug patterns close (ADR-0013).
        var diags = Analyze($$"""
            module Test
            union Shape {
              Rect(Width: Integer, Height: Integer)
              Dot
            }
            pure Area(s: Shape): Integer {
              return match s {
                Rect(w, h) => w * h,
                Dot => 0,
              };
            }
            """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticCodes.PositionalVariantConstruction, d.Code);
        Assert.Contains("Rect", d.Message);
    }
}
