using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

public class CodeGenIsolationTests
{
    private const string ModuleA = """
        module Alpha.Billing

        type Cents: Integer
          check value >= 0 rejects NegativeCents("cannot be negative")

        union Status {
          Open
          Closed(Reason: String)
        }

        shape Invoice {
          Amount: Cents
          Status: Status

          transitions on Status {
            Close(reason: String): Open => Closed(reason)
          }
        }

        pure TotalWithFee(invoice: Invoice, fee: Cents): Integer
        {
          return invoice.Amount + fee

          verify "adds fee" {
            (Invoice(10, Status.Open), 5) == 15
          }
        }
        """;

    private const string ModuleB = """
        module Beta.Shipping

        type Grams: Integer
          check value > 0 rejects NonPositiveGrams("must be positive")

        union ParcelState {
          Queued
          Shipped(Tracking: String)
        }

        shape Parcel {
          Weight: Grams
          State: ParcelState

          transitions on State {
            Dispatch(tracking: String): Queued => Shipped(tracking)
          }
        }

        pure Heavier(parcel: Parcel, extra: Grams): Integer
        {
          return parcel.Weight + extra

          verify "adds extra" {
            (Parcel(20, ParcelState.Queued), 3) == 23
          }
        }
        """;

    [Fact]
    public void InterleavedLazyEmitEnumerators_OnSameThread_MatchSequentialEmission()
    {
        var modA = TrulicParser.Parse(ModuleA);
        var modB = TrulicParser.Parse(ModuleB);

        var expectedA = CSharpEmitter.Emit(modA).ToList();
        var expectedB = CSharpEmitter.Emit(modB).ToList();

        var actualA = new List<(string HintName, string SourceText)>();
        var actualB = new List<(string HintName, string SourceText)>();

        using var enumA = CSharpEmitter.Emit(modA).GetEnumerator();
        using var enumB = CSharpEmitter.Emit(modB).GetEnumerator();
        var hasA = true;
        var hasB = true;
        while (hasA || hasB)
        {
            if (hasA)
            {
                hasA = enumA.MoveNext();
                if (hasA) actualA.Add(enumA.Current);
            }
            if (hasB)
            {
                hasB = enumB.MoveNext();
                if (hasB) actualB.Add(enumB.Current);
            }
        }

        Assert.Equal(expectedA, actualA);
        Assert.Equal(expectedB, actualB);
    }

    [Fact]
    public void ParallelEmit_MatchesSequentialEmission_AcrossConcurrentThreads()
    {
        var parsedA = TrulicParser.Parse(ModuleA);
        var parsedB = TrulicParser.Parse(ModuleB);
        var analyzedA = SemanticAnalyzer.Analyze([parsedA]).Modules[0];
        var analyzedB = SemanticAnalyzer.Analyze([parsedB]).Modules[0];

        var expectedA = CSharpEmitter.Emit(analyzedA, [analyzedA]).ToList();
        var expectedB = CSharpEmitter.Emit(analyzedB, [analyzedB]).ToList();

        var results = new IReadOnlyList<(string HintName, string SourceText)>[16];
        Parallel.For(0, results.Length, i =>
        {
            var module = i % 2 == 0 ? analyzedA : analyzedB;
            results[i] = CSharpEmitter.Emit(module, [module]).ToList();
        });

        for (var i = 0; i < results.Length; i++)
        {
            var expected = i % 2 == 0 ? expectedA : expectedB;
            Assert.Equal(expected, results[i]);
        }
    }
}
