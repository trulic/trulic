using System.Collections.Generic;
using System.Linq;
using Microsoft.Z3;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The encoder reads the conversion the typed table records (#1241, AC4): an
/// <c>Integer</c> value at a <c>Decimal</c> slot is a widening there, which
/// the emitter spells as a cast and the encoder states as <c>to_real</c>, so
/// the term is a real wherever the program's value is a <c>decimal</c>. A
/// value that fills its slot as it is keeps its own sort.
/// </summary>
public class TableConversionEncodingTests
{
    private const string Source = """
        module Test.Widen

        pure Price(n: Integer): Decimal {
          return n;
        }

        pure Count(n: Integer): Integer {
          return n;
        }
        """;

    private static (ModuleAnalysis Analysis, AstNode Value) Returned(string function)
    {
        var module = TrulicParser.Parse(Source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.Name == function);
        var value = fn.Body!.Statements.OfType<ReturnStatement>().Single().Value!;
        return (ModuleAnalysis.Build(module, [module]), value);
    }

    private static Z3_sort_kind EncodedSort(string function)
    {
        var (analysis, value) = Returned(function);
        using var ctx = new Context();
        var encoder = new SmtExprEncoder(ctx) { TableWidens = SmtEncoder.TableWidensOf(analysis) };
        var env = new Dictionary<string, Expr> { ["n"] = ctx.MkIntConst("n") };
        return encoder.Encode(value, env).Sort.SortKind;
    }

    [Fact]
    public void AnIntegerAtADecimalSlot_IsEncodedAsTheRealTheTableWidensItTo()
    {
        var (analysis, value) = Returned("Price");
        Assert.True(SmtEncoder.TableWidensOf(analysis)(value));
        Assert.Equal(Z3_sort_kind.Z3_REAL_SORT, EncodedSort("Price"));
    }

    [Fact]
    public void AnIntegerAtAnIntegerSlot_KeepsItsSort()
    {
        var (analysis, value) = Returned("Count");
        Assert.False(SmtEncoder.TableWidensOf(analysis)(value));
        Assert.Equal(Z3_sort_kind.Z3_INT_SORT, EncodedSort("Count"));
    }
}
