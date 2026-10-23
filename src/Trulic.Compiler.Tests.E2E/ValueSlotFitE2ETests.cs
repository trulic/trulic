using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A value whose built-in base does not convert to its slot's is one error at
/// the value, wherever the slot is (#1241, guarantee 1): a quotient at an
/// imported alias's payload field, a quotient at an intrinsic's argument in a
/// check clause, a number as a check condition, a text at an alias over a
/// number in a rejects payload. Each passed check and failed in the host.
/// Values that convert run.
/// </summary>
public class ValueSlotFitE2ETests
{
    private static List<Diagnostic> Errors(params string[] sources) =>
        [.. SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    [Fact]
    public void ValuesThatConvertToTheirSlot_Run()
    {
        var rows = ListSlotElementGridTests.RunRows(["""
            module Test.Slot
            type Count: Integer
            type Money: Decimal
            pure Base(n: Count): Integer
              verify "base" { (2) == 2 }
            {
              return n;
            }
            pure Widen(n: Integer): Decimal
              verify "widens" { (2) == 2 }
            {
              return n;
            }
            pure Halve(n: Integer): Count
              verify "halves" { (5) == 2 }
            {
              return n / 2 rounded Floor to 0;
            }
            error BadBlob {
              Empty
            }
            shape Blob {
              Data: Bytes
              check Data.take(1).length() > 0 rejects BadBlob.Empty
            }
            pure Size(b: Blob): Integer
              verify "counts" { (Blob { Data: Bytes.FromHex("0102") }) == 2 }
            {
              return b.Data.length();
            }
            """], withActual: true);
        Assert.Equal(["base: Pass", "widens: Pass", "halves: Pass", "counts: Pass"], rows);
    }

    [Fact]
    public void AQuotientAtAnImportedAliasPayload_IsOneErrorAtTheQuotient()
    {
        var error = Assert.Single(Errors("""
            module Test.Lib
            type Count: Integer
            union Signal {
              Idle
              Ready(Value: Count)
            }
            """, """
            module Test.App
            import Test.Lib { Signal }
            type Count: Integer
            pure Emit(n: Integer): Signal
              verify "emits" { (4) == Signal.Ready(2) }
            {
              return Signal.Ready(n / 2);
            }
            """));
        Assert.Equal(DiagnosticCodes.DivisionResultRequiresExplicitRounding, error.Code);
        Assert.Equal((7, 23), (error.Location.Line, error.Location.Column));
    }

    [Fact]
    public void AnAliasAtAnotherAlias_IsOneErrorAtTheValue()
    {
        var error = Assert.Single(Errors("""
            module Test.Slot
            type Count: Integer
            type Money: Decimal
            pure Widen(n: Count): Money
              verify "widens" { (2) == 2 }
            {
              return n;
            }
            """));
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.Equal("`n` is `Count`, and this slot is `Money`: an alias converts to its base, never to another alias", error.Message);
    }

    [Theory]
    [InlineData("""
        module Test.Slot
        error BadBlob {
          Empty
        }
        shape Blob {
          Data: Bytes
          check Data.take(1 / 2).length() > 0 rejects BadBlob.Empty
          example E {
            Data: Bytes.FromHex("0102")
          }
        }
        """, DiagnosticCodes.DivisionResultRequiresExplicitRounding)]
    [InlineData("""
        module Test.Slot
        error AgeError {
          InvalidAge
        }
        type Age: Integer
          check value rejects AgeError.InvalidAge
        pure Ok(a: Age): Age
          verify "ok" { (20) == 20 }
        {
          return a;
        }
        """, DiagnosticCodes.ScalarSlotTypeMismatch)]
    [InlineData("""
        module Test.Slot
        type Money: Decimal
        error E {
          Over(Cost: Money)
        }
        pure F(n: Integer): Integer
          rejects E
          verify "rows" {
            (0) == 0
            (1) rejects Over("not a number")
          }
        {
          if (n == 1) { reject E.Over { Cost: 1.0 }; }
          return n;
        }
        """, DiagnosticCodes.ScalarSlotTypeMismatch)]
    public void AValueItsSlotDoesNotHold_IsOneError(string source, string code)
    {
        var error = Assert.Single(Errors(source));
        Assert.Equal(code, error.Code);
    }
}
